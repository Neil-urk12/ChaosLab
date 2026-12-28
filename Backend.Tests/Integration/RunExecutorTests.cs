using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Domain.Enums;
using Backend.Features.ApiSpecs;
using Backend.Features.Environments;
using Backend.Features.Projects;
using Backend.Features.Scenarios;
using Backend.Features.TestRuns;
using Backend.Infrastructure.Data;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Tests.Integration;

[Collection(PostgreSqlCollection.Name)]
public sealed class RunExecutorTests(PostgreSqlFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    internal const string Token = "executor-test-token";

    private const string Spec = """
        openapi: 3.0.3
        info: {title: Orders, version: "1.0"}
        security: [{bearerAuth: []}]
        components:
          securitySchemes:
            bearerAuth: {type: http, scheme: bearer}
        paths:
          /orders/{id}:
            get:
              parameters: [{name: id, in: path, required: true, schema: {type: integer, example: 7}}]
              responses: {"200": {description: ok, content: {application/json: {schema: {type: object}}}}}
          /orders:
            post:
              parameters: [{name: Idempotency-Key, in: header, required: true, schema: {type: string, example: spec-key}}]
              requestBody:
                required: true
                content: {application/vnd.orders+json: {example: {item: book}}}
              responses: {"201": {description: created}, "503": {description: down}}
          /items/{sku}:
            get:
              parameters: [{name: sku, in: path, required: true, schema: {type: string}}]
              responses: {"200": {description: ok}}
          /stream:
            get:
              responses: {"200": {description: ok}}
          /echo:
            get:
              responses: {"200": {description: ok}}
        """;

    internal sealed record Received(
        string Method, string Path, string? Authorization, string? IdempotencyKey, string? ContentType, string Body,
        string? Cookie, string Query, string? Tenant = null);

    [Fact]
    public async Task Runs_direct_faults_records_every_request_and_finishes_the_run()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);

        Guid Pick(string method, string path, ScenarioType type) =>
            scenarios.Single(s => s.HttpMethod == method && s.Path == path && s.Type == type).Id;
        var latency = Pick("GET", "/orders/{id}", ScenarioType.Latency);
        var drop = Pick("GET", "/orders/{id}", ScenarioType.TimeoutDrop);
        var dependency = Pick("POST", "/orders", ScenarioType.DnsFailure);
        var duplicate = Pick("POST", "/orders", ScenarioType.DuplicateRequest);
        var noExample = Pick("GET", "/items/{sku}", ScenarioType.Latency);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/projects/{projectId}/scenarios/{latency}",
            new { parameters = new { delayMs = 10 } })).StatusCode);
        var runId = await CreateRunAsync(client, projectId, [latency, drop, dependency, duplicate, noExample]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        var run = await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json);
        // A dependency failure needs a dependency URL and /items/{sku} has no example, so only some scenarios ran.
        Assert.Equal((TestRunStatus.PartiallyCompleted, 5, 5, 1), (run!.Status, run.CompletedScenarios, run.TotalScenarios, run.SkippedScenarios));
        Assert.NotNull(run.StartedAt);
        Assert.NotNull(run.CompletedAt);
        Assert.Null(run.Live);
        // A finished run lists every execution, skipped ones included, not just the failing timelines.
        Assert.Equal(5, run.Scenarios!.Count);
        Assert.Contains(run.Scenarios, row => row.Status == ScenarioExecutionStatus.Skipped);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations)
            .Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);

        Assert.Equal((ScenarioExecutionStatus.Skipped, RunExecutor.NoDependency),
            (executions[dependency].Status, executions[dependency].FailureReason));
        Assert.Empty(executions[dependency].Observations);
        Assert.Equal(ScenarioExecutionStatus.Failed, executions[noExample].Status);
        Assert.Contains("\"sku\"", executions[noExample].FailureReason);

        // A read's three baseline samples, then the delayed request; all on the spec path, authenticated, with the example id filled in.
        var latencyObservations = executions[latency].Observations.OrderBy(o => o.AttemptNo).ToList();
        Assert.Equal(ScenarioExecutionStatus.Completed, executions[latency].Status);
        Assert.Equal([(1, 200), (2, 200), (3, 200), (4, 200)], latencyObservations.Select(o => (o.AttemptNo, o.UpstreamStatusCode ?? 0)));
        Assert.All(latencyObservations, o => Assert.Equal(("GET", "/orders/{id}", ObservationOutcomeType.Forwarded),
            (o.RequestMethod, o.RequestPath, o.OutcomeType)));
        Assert.Equal(10, latencyObservations[^1].Metadata.RootElement.GetProperty("delayMs").GetInt32());
        Assert.Equal("{\"id\":7}", latencyObservations[^1].Metadata.RootElement.GetProperty("body").GetString());

        var dropObservations = executions[drop].Observations.OrderBy(o => o.AttemptNo).ToList();
        // Three baseline samples, the dropped request, then the recovery request that shows the target still answers.
        Assert.Equal([ObservationOutcomeType.Forwarded, ObservationOutcomeType.Forwarded, ObservationOutcomeType.Forwarded,
            ObservationOutcomeType.Dropped, ObservationOutcomeType.Forwarded], dropObservations.Select(o => o.OutcomeType));
        Assert.Null(dropObservations[^2].UpstreamStatusCode);

        // Each scenario that ran was evaluated into one finding; the skipped and the failed one were not.
        var findings = await db.ResilienceFindings.AsNoTracking().Where(f => f.TestRunId == runId).ToDictionaryAsync(f => f.ScenarioExecutionId!.Value);
        Assert.Equal(3, findings.Count);
        // The target never meets a runner-side delay, so Latency cannot pass (PROJECT.md 12.3, decision 11).
        Assert.Equal((ResiliencePattern.Timeout, ResilienceFindingOutcome.Inconclusive, ScenarioOutcome.Inconclusive),
            (findings[executions[latency].Id].Pattern, findings[executions[latency].Id].Outcome, executions[latency].Outcome));
        Assert.Equal(ResilienceFindingOutcome.Passed, findings[executions[drop].Id].Outcome);
        // Both copies were accepted and nothing read the records back, so the responses alone decide nothing.
        Assert.Equal((ResiliencePattern.Idempotency, ResilienceFindingOutcome.Inconclusive),
            (findings[executions[duplicate].Id].Pattern, findings[executions[duplicate].Id].Outcome));
        Assert.Null(executions[dependency].Outcome);
        // Some scenarios never ran, so the run is not scored.
        var stored = await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        Assert.Equal((null, null, null), (stored.ResilienceScore, stored.EvidenceCoverage, stored.CategoryScores));
        Assert.Empty(await db.EndpointResults.AsNoTracking().Where(r => r.TestRunId == runId).ToListAsync());

        // Two copies, no baseline, sharing one idempotency key.
        var copies = executions[duplicate].Observations.OrderBy(o => o.AttemptNo).ToList();
        Assert.Equal([1, 2], copies.Select(o => o.AttemptNo));
        Assert.Single(copies.Select(o => o.CorrelationId).Distinct());
        Assert.NotNull(copies[0].CorrelationId);

        var posts = received.Where(r => r.Method == "POST").ToList();
        Assert.Equal(2, posts.Count);
        // The body goes out as the spec's own JSON media type.
        Assert.All(posts, post => Assert.Equal("application/vnd.orders+json", post.ContentType));
        Assert.All(posts, post => Assert.Equal(("/v1/orders", "book", copies[0].CorrelationId.ToString()),
            (post.Path, JsonDocument.Parse(post.Body).RootElement.GetProperty("item").GetString(), post.IdempotencyKey)));
        // The preflight probe calls the base URL itself, without the credential.
        Assert.All(received.Where(r => r.Path != "/v1"), r => Assert.Equal($"Bearer {Token}", r.Authorization));
        Assert.Contains(received, r => r.Method == "GET" && r.Path == "/v1/orders/7");
        // The target sets a session cookie on every response; no later request sends it back.
        Assert.All(received, r => Assert.Null(r.Cookie));
    }

    [Fact]
    public async Task Injector_faults_keep_the_targets_answer_beside_what_the_runner_was_made_to_see()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);

        Guid Pick(string method, string path, ScenarioType type) =>
            scenarios.Single(s => s.HttpMethod == method && s.Path == path && s.Type == type).Id;
        var storm = Pick("POST", "/orders", ScenarioType.ServerErrorStorm);
        var throttle = Pick("GET", "/orders/{id}", ScenarioType.Throttle429);
        var malformed = Pick("GET", "/orders/{id}", ScenarioType.MalformedJson);
        var empty = Pick("GET", "/orders/{id}", ScenarioType.EmptyResponse);
        var drip = Pick("GET", "/orders/{id}", ScenarioType.SlowDrip);
        var expired = Pick("GET", "/orders/{id}", ScenarioType.AuthExpiry);
        var missing = Pick("GET", "/echo", ScenarioType.AuthExpiry);
        // /items/{sku} has no example, so a forbidden scenario there could be mistaken for a spec problem.
        var forbidden = Pick("GET", "/items/{sku}", ScenarioType.AuthExpiry);
        await SetParametersAsync(client, projectId, storm, new { status = 503, count = 2, probability = 1 });
        await SetParametersAsync(client, projectId, throttle, new { retryAfterSeconds = 0 });
        await SetParametersAsync(client, projectId, drip, new { bytes = 2, intervalMs = 5 });
        await SetParametersAsync(client, projectId, missing, new { credential = "missing" });
        await SetParametersAsync(client, projectId, forbidden, new { credential = "forbidden" });
        var runId = await CreateRunAsync(client, projectId, [storm, throttle, malformed, empty, drip, expired, missing, forbidden]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations)
            .Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);
        List<Backend.Domain.Entities.HttpObservation> Of(Guid scenario) => executions[scenario].Observations.OrderBy(o => o.AttemptNo).ToList();
        static string? Text(Backend.Domain.Entities.HttpObservation o, string key) =>
            o.Metadata.RootElement.TryGetProperty(key, out var value) ? value.GetString() : null;
        static (ObservationOutcomeType, int, int) Seen(Backend.Domain.Entities.HttpObservation o) =>
            (o.OutcomeType, o.UpstreamStatusCode ?? 0, o.ClientStatusCode ?? 0);

        // A forbidden credential can't be produced; everything else ran and was judged into one finding each.
        Assert.Equal((ScenarioExecutionStatus.Skipped, RunExecutor.ForbiddenNeedsAccount),
            (executions[forbidden].Status, executions[forbidden].FailureReason));
        Assert.All(new[] { storm, throttle, malformed, empty, drip, expired, missing },
            id => Assert.True(executions[id] is { Status: ScenarioExecutionStatus.Completed, Outcome: not null }));
        var judged = await db.ResilienceFindings.AsNoTracking().Where(f => f.TestRunId == runId).ToListAsync();
        Assert.Equal(7, judged.Count);
        Assert.All(judged, finding => Assert.NotNull(finding.Category));

        // 5xx Storm: the target answered every attempt; the runner saw 503 twice, then the answer got through.
        var stormRows = Of(storm);
        Assert.Equal([
            (ObservationOutcomeType.Forwarded, 200, 200), (ObservationOutcomeType.ModifiedResponse, 200, 503),
            (ObservationOutcomeType.ModifiedResponse, 200, 503), (ObservationOutcomeType.Forwarded, 200, 200)
        ], stormRows.Select(Seen));
        Assert.Equal(["baseline", "fault", "fault", "recovery"], stormRows.Select(o => Text(o, "phase")));
        // The retries are one logical operation: one idempotency key, not the baseline's.
        var retryKey = Assert.Single(stormRows.Skip(1).Select(o => o.CorrelationId).Distinct());
        Assert.NotNull(retryKey);
        var keys = received.Where(r => r.Method == "POST").Select(r => r.IdempotencyKey).ToList();
        Assert.Equal((4, 3), (keys.Count, keys.Count(key => key == retryKey.ToString())));

        // 429 Throttle: 429 with Retry-After, then the request after the wait. Reads end with the fault and the recovery.
        var throttleRows = Of(throttle);
        Assert.Equal((ObservationOutcomeType.ModifiedResponse, 200, 429), Seen(throttleRows[^2]));
        Assert.Equal("0", throttleRows[^2].Metadata.RootElement.GetProperty("clientHeaders").GetProperty("Retry-After").GetString());
        Assert.Equal("recovery", Text(throttleRows[^1], "phase"));

        // Malformed JSON and Empty Response, which end with the fault: the target's body is kept, the runner's copy is cut in half or gone.
        var malformedRow = Of(malformed)[^1];
        Assert.Equal((ObservationOutcomeType.ModifiedResponse, 200, 200), Seen(malformedRow));
        Assert.Equal(("{\"id\":7}", "{\"id"), (Text(malformedRow, "body"), Text(malformedRow, "clientBody")));
        var emptyRow = Of(empty)[^1];
        Assert.Equal((ObservationOutcomeType.ModifiedResponse, "{\"id\":7}", ""), (emptyRow.OutcomeType, Text(emptyRow, "body"), Text(emptyRow, "clientBody")));

        // Slow Drip: the whole body arrived, two bytes at a time with a pause after each read.
        var dripRows = Of(drip);
        var dripRow = dripRows[^2];
        Assert.Equal((ObservationOutcomeType.ModifiedResponse, 200, 200), Seen(dripRow));
        Assert.Equal((8L, "{\"id\":7}", (string?)null), (dripRow.ResponseBytes, Text(dripRow, "body"), Text(dripRow, "clientBody")));
        Assert.True(dripRow.DurationMs >= 15, $"The drip took {dripRow.DurationMs} ms.");
        Assert.Equal("recovery", Text(dripRows[^1], "phase"));

        // Auth Expiry: the target got the altered credential and its real answer was recorded as it came.
        var expiredRows = Of(expired);
        Assert.Equal(["baseline", "baseline", "baseline", "fault", "recovery"], expiredRows.Select(o => Text(o, "phase")));
        Assert.Equal(("expired", "invalid", ObservationOutcomeType.Forwarded),
            (Text(expiredRows[^2], "credential"), Text(expiredRows[^2], "sent"), expiredRows[^2].OutcomeType));
        Assert.Equal("/v1/orders/7", Assert.Single(received, r => r.Authorization == $"Bearer {FaultInjector.InvalidCredential}").Path);
        var echoes = received.Where(r => r.Path == "/v1/echo").Select(r => r.Authorization).ToList();
        Assert.Equal([$"Bearer {Token}", $"Bearer {Token}", $"Bearer {Token}", null, $"Bearer {Token}"], echoes);
    }

    [Fact]
    public async Task Dependency_failure_cuts_the_targets_calls_through_the_simulator_and_logs_them()
    {
        var received = new ConcurrentQueue<Received>();
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        // On every POST /orders the target calls its dependency through the simulator, gives up after 300 ms, and
        // answers 503 when the call fails. The dependency is the target's own GET /7.
        using var outbound = factory.CreateClient();
        string? simulatorUrl = null;
        var callsDependency = true;
        // With a breaker: after two failed calls in a row, the target answers 503 without calling for three seconds,
        // long enough for the rest of the burst and the first recovery request, short of RunExecutor's 5 s poll.
        var breaker = false;
        var failures = 0;
        var openUntil = DateTime.MinValue;
        // Set: the target's answer once its dependency call succeeds, in place of the dependency's own status.
        int? answer = null;
        using var listener = StartTarget(received, out var baseUrl, async () =>
        {
            if (!callsDependency)
                return 200;
            if (breaker && DateTime.UtcNow < openUntil)
                return 503;
            using var patience = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            try
            {
                using var response = await outbound.GetAsync($"{simulatorUrl}/7?source=target", patience.Token);
                failures = 0;
                return answer ?? (int)response.StatusCode;
            }
            catch (Exception)
            {
                if (breaker && ++failures >= 2)
                    (openUntil, failures) = (DateTime.UtcNow.AddSeconds(3), 0);
                return 503;
            }
        });
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var environmentUrl = $"/api/projects/{projectId}/environment";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(environmentUrl, new
            { baseUrl, kind = "Staging", requestTimeoutSeconds = 5, verifyTls = true, authorized = true, dependencyUrl = baseUrl })).StatusCode);
        var target = (await client.GetFromJsonAsync<GetEnvironment.Response>(environmentUrl, Json))!.Target!;
        simulatorUrl = $"/api/simulator/{target.SimulatorToken}";
        // The route needs no sign-in, and a token it does not know forwards nowhere. The environment id is not a key:
        // it does not match the route, so it is an ordinary API path that needs sign-in.
        Assert.Equal(HttpStatusCode.NotFound, (await outbound.GetAsync($"/api/simulator/{DependencySimulator.NewToken()}/7")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await outbound.GetAsync($"/api/simulator/{target.Id}/7")).StatusCode);
        // A signed-in browser that follows a link here: its session cookie stays with ChaosLab, and the dependency's
        // answer can neither run script nor set cookies on ChaosLab's origin.
        using (var browsed = await client.GetAsync($"{simulatorUrl}/7?source=browser"))
        {
            Assert.Equal(HttpStatusCode.OK, browsed.StatusCode);
            Assert.False(browsed.Headers.Contains("Set-Cookie"));
            Assert.Equal("sandbox", Assert.Single(browsed.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("nosniff", Assert.Single(browsed.Headers.GetValues("X-Content-Type-Options")));
        }
        Assert.Null(received.Single(r => r.Query == "?source=browser").Cookie);

        var scenario = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.DnsFailure).Id;
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        async Task<Backend.Domain.Entities.ScenarioExecution> RunAsync(string dependency, int? requests = null, bool baselineRequests = true)
        {
            await SetParametersAsync(client, projectId, scenario, requests is null ? new { dependency } : new { dependency, requests });
            var runId = await CreateRunAsync(client, projectId, [scenario], baselineRequests: baselineRequests);
            Assert.True(await executor.TickAsync(CancellationToken.None));
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ScenarioExecutions.AsNoTracking()
                .Include(e => e.Observations).Include(e => e.TestRun).SingleAsync(e => e.TestRunId == runId);
        }
        static List<(string?, int)> Seen(Backend.Domain.Entities.ScenarioExecution execution) => execution.Observations
            .OrderBy(o => o.AttemptNo).Select(o => (o.Metadata.RootElement.GetProperty("phase").GetString(), o.UpstreamStatusCode ?? 0)).ToList();
        static List<JsonElement> Calls(Backend.Domain.Entities.ScenarioExecution execution)
        {
            var log = execution.Observations.Single(o => o.AttemptNo == 2).Metadata.RootElement.GetProperty("dependencyCalls");
            var calls = log.GetProperty("calls").EnumerateArray().ToList();
            Assert.Equal(calls.Count, log.GetProperty("total").GetInt32());
            return calls;
        }

        // Unresolvable: the call is cut at once. Before and after the fault it is forwarded, query included.
        var unresolvable = await RunAsync("unresolvable");
        Assert.Equal((ScenarioExecutionStatus.Completed, TestRunStatus.Completed), (unresolvable.Status, unresolvable.TestRun.Status));
        Assert.Equal([("baseline", 200), ("fault", 503), ("recovery", 200)], Seen(unresolvable));
        var call = Assert.Single(Calls(unresolvable));
        Assert.Equal(("GET", "/7"), (call.GetProperty("method").GetString(), call.GetProperty("path").GetString()));
        Assert.Equal(2, received.Count(r => r.Method == "GET" && r.Path == "/v1/7" && r.Query == "?source=target"));
        // Three findings from the one scenario: a single call is no retry to judge, a controlled 503 contains the
        // failure but offers nothing in its place. The scenario takes the worst of them.
        Assert.Equal(ScenarioOutcome.Degraded, unresolvable.Outcome);
        await using (var scope = factory.Services.CreateAsyncScope())
            Assert.Equal(
                [
                    ((ScoringCategory?)ScoringCategory.Retry, ResilienceFindingOutcome.Inconclusive),
                    (ScoringCategory.GracefulDegradation, ResilienceFindingOutcome.Degraded),
                    (ScoringCategory.DependencyFailure, ResilienceFindingOutcome.Passed)
                ],
                (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ResilienceFindings.AsNoTracking()
                    .Where(f => f.ScenarioExecutionId == unresolvable.Id).ToListAsync())
                .OrderBy(f => f.Category).Select(f => (f.Category, f.Outcome)));

        // Unreachable: silence instead, so the target waited out its own 300 ms before answering.
        var unreachable = await RunAsync("unreachable");
        Assert.Equal([("baseline", 200), ("fault", 503), ("recovery", 200)], Seen(unreachable));
        Assert.Single(Calls(unreachable));
        Assert.InRange(unreachable.Observations.Single(o => o.AttemptNo == 2).DurationMs!.Value, 250, 4000);

        // A target that answers without calling its dependency never met the fault; what was sent stays as evidence.
        callsDependency = false;
        var missed = await RunAsync("unresolvable");
        Assert.Equal((ScenarioExecutionStatus.Skipped, RunExecutor.SimulatorNotInPath), (missed.Status, missed.FailureReason));
        Assert.Equal([("baseline", 200), ("fault", 200)], Seen(missed));

        // A target with a circuit breaker: two cut calls open it, the next two requests make no call, and the first
        // request after the fault still meets it open. The runner asks again until it has closed, and judges that one.
        (callsDependency, breaker) = (true, true);
        var tripped = await RunAsync("unresolvable", requests: 4);
        Assert.Equal(
            [("baseline", 200), ("fault", 503), ("fault", 503), ("fault", 503), ("fault", 503), ("recovery", 503), ("recovery", 200)],
            Seen(tripped));
        Assert.Equal([1, 1, 0, 0], tripped.Observations.OrderBy(o => o.AttemptNo).Skip(1).Take(4)
            .Select(o => o.Metadata.RootElement.GetProperty("dependencyCalls").GetProperty("total").GetInt32()));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var finding = await db.ResilienceFindings.AsNoTracking()
                .SingleAsync(f => f.ScenarioExecutionId == tripped.Id && f.Pattern == ResiliencePattern.CircuitBreaker);
            Assert.Equal((ScoringCategory.DependencyFailure, ResilienceFindingOutcome.Passed), (finding.Category, finding.Outcome));
            // Once the breaker opened, the isolation finding is judged on the faulted request; recovery is the breaker finding's.
            Assert.Equal(ResilienceFindingOutcome.Passed, (await db.ResilienceFindings.AsNoTracking()
                .SingleAsync(f => f.ScenarioExecutionId == tripped.Id && f.Pattern == ResiliencePattern.DependencyFailure)).Outcome);
        }

        // Without a baseline a 4xx may be the endpoint's normal answer: once the breaker has closed and the target
        // answers 422, the runner stops asking instead of polling out the whole wait, and the breaker's closing is unknown.
        answer = 422;
        var unknown = await RunAsync("unresolvable", requests: 4, baselineRequests: false);
        Assert.Equal([("fault", 503), ("fault", 503), ("fault", 503), ("fault", 503), ("recovery", 503), ("recovery", 422)], Seen(unknown));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(ResilienceFindingOutcome.Inconclusive, (await db.ResilienceFindings.AsNoTracking()
                .SingleAsync(f => f.ScenarioExecutionId == unknown.Id && f.Pattern == ResiliencePattern.CircuitBreaker)).Outcome);
            // The unknown closing is the breaker finding's; isolation is judged on the contained fault alone.
            Assert.Equal(ResilienceFindingOutcome.Passed, (await db.ResilienceFindings.AsNoTracking()
                .SingleAsync(f => f.ScenarioExecutionId == unknown.Id && f.Pattern == ResiliencePattern.DependencyFailure)).Outcome);
        }
    }

    [Fact]
    public async Task Faults_in_the_dependency_path_reach_the_target_through_the_simulator()
    {
        var received = new ConcurrentQueue<Received>();
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        // On GET /orders the target reads {"id": n} from its dependency (its own GET /7) through the simulator. It tries
        // a 5xx or 429 again up to three times, waiting as long as Retry-After asks or else 150 ms, and answers 502 when
        // the dependency's body is not the JSON it expects.
        using var outbound = factory.CreateClient();
        string? simulatorUrl = null;
        using var listener = StartTarget(received, out var baseUrl, async () =>
        {
            for (var attempt = 1; ; attempt++)
            {
                using var response = await outbound.GetAsync($"{simulatorUrl}/7");
                if ((int)response.StatusCode is 429 or >= 500)
                {
                    if (attempt == 4)
                        return 503;
                    await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMilliseconds(150));
                    continue;
                }
                try
                {
                    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    return body.RootElement.TryGetProperty("id", out _) ? 200 : 502;
                }
                catch (JsonException) { return 502; }
            }
        });
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: """
            openapi: 3.0.3
            info: {title: Orders, version: "1.0"}
            security: [{bearerAuth: []}]
            components:
              securitySchemes:
                bearerAuth: {type: http, scheme: bearer}
            paths:
              /orders:
                get:
                  responses: {"200": {description: ok, content: {application/json: {schema: {type: object}}}}}
            """);
        var environmentUrl = $"/api/projects/{projectId}/environment";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(environmentUrl, new
            { baseUrl, kind = "Staging", requestTimeoutSeconds = 5, verifyTls = true, authorized = true, dependencyUrl = baseUrl })).StatusCode);
        simulatorUrl = $"/api/simulator/{(await client.GetFromJsonAsync<GetEnvironment.Response>(environmentUrl, Json))!.Target!.SimulatorToken}";

        Guid Pick(ScenarioType type) => scenarios.Single(s => s.Type == type).Id;
        var storm = Pick(ScenarioType.ServerErrorStorm);
        var throttle = Pick(ScenarioType.Throttle429);
        var malformed = Pick(ScenarioType.MalformedJson);
        var empty = Pick(ScenarioType.EmptyResponse);
        await SetParametersAsync(client, projectId, storm, new { status = 503, count = 2, probability = 1.0, path = "dependency" });
        await SetParametersAsync(client, projectId, throttle, new { retryAfterSeconds = 1, path = "dependency" });
        await SetParametersAsync(client, projectId, malformed, new { variant = "invalidSyntax", path = "dependency" });
        await SetParametersAsync(client, projectId, empty, new { path = "dependency" });
        // Side by side, each of them waits and then runs alone, so none meets another's fault.
        var runId = await CreateRunAsync(client, projectId, [storm, throttle, malformed, empty], concurrency: 4);
        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(TestRunStatus.Completed, (await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId)).Status);
        var executions = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations)
            .Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);
        var findings = await db.ResilienceFindings.AsNoTracking().Where(f => f.TestRunId == runId).ToListAsync();
        // The target's answer to the faulted request, which of its dependency calls the fault changed, and the findings.
        List<long> Check(Guid scenario, int status, bool[] injected, params (ScoringCategory?, ResilienceFindingOutcome)[] expected)
        {
            var execution = executions[scenario];
            Assert.Equal(ScenarioExecutionStatus.Completed, execution.Status);
            var rows = execution.Observations.OrderBy(o => o.AttemptNo).ToList();
            Assert.Equal(["baseline", "baseline", "baseline", "fault", "recovery"], rows.Select(o => o.Metadata.RootElement.GetProperty("phase").GetString()));
            // The runner's own requests are left alone: the fault was met by the target, not the runner.
            Assert.All(rows, o => Assert.Equal(ObservationOutcomeType.Forwarded, o.OutcomeType));
            Assert.Equal(status, rows[^2].UpstreamStatusCode);
            var calls = rows[^2].Metadata.RootElement.GetProperty("dependencyCalls").GetProperty("calls").EnumerateArray().ToList();
            Assert.All(calls, call => Assert.Equal(("GET", "/7"), (call.GetProperty("method").GetString(), call.GetProperty("path").GetString())));
            Assert.Equal(injected, calls.Select(call => call.GetProperty("injected").GetBoolean()));
            Assert.Equal(expected, findings.Where(f => f.ScenarioExecutionId == execution.Id).OrderBy(f => f.Category).Select(f => (f.Category, f.Outcome)));
            return calls.Select(call => call.GetProperty("atMs").GetInt64()).ToList();
        }

        // Two 503s, then the dependency's own answer: retried with pauses, and the caller got its answer.
        Check(storm, 200, [true, true, false],
            (ScoringCategory.Retry, ResilienceFindingOutcome.Passed), (ScoringCategory.GracefulDegradation, ResilienceFindingOutcome.Passed));
        // One 429 with Retry-After: 1, waited out before the call the dependency answered.
        var throttled = Check(throttle, 200, [true, false], (ScoringCategory.RateLimit, ResilienceFindingOutcome.Passed));
        Assert.True(throttled[1] - throttled[0] >= 1000, $"The second call came {throttled[1] - throttled[0]} ms after the 429.");
        // The runner waits out Retry-After too before its recovery request, so a target still honouring it isn't met by the next fault.
        var throttleRows = executions[throttle].Observations.OrderBy(o => o.AttemptNo).ToList();
        var gap = throttleRows[^1].RequestStartedAt - throttleRows[^2].RequestCompletedAt!.Value;
        Assert.True(gap >= TimeSpan.FromSeconds(1), $"The recovery request came {gap.TotalMilliseconds} ms after the faulted one.");
        // A body the target could not read, answered with a controlled 502.
        Check(malformed, 502, [true], (ScoringCategory.ResponseValidation, ResilienceFindingOutcome.Passed));
        Check(empty, 502, [true], (ScoringCategory.ResponseValidation, ResilienceFindingOutcome.Passed));
    }

    [Fact]
    public async Task A_forwarded_dependency_call_is_logged_on_arrival_and_an_answer_without_a_body_is_left_alone()
    {
        var received = new ConcurrentQueue<Received>();
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        // On GET /orders the target calls its dependency (itself) through the simulator, and answers 503 after 300 ms
        // without cancelling the call, like a timeout that only stops waiting.
        using var outbound = factory.CreateClient();
        string? simulatorUrl = null;
        var dependencyPath = "slow";
        using var listener = StartTarget(received, out var baseUrl, async () =>
        {
            var call = outbound.GetAsync($"{simulatorUrl}/{dependencyPath}");
            if (await Task.WhenAny(call, Task.Delay(300)) != call)
                return 503;
            using var response = await call;
            return response.IsSuccessStatusCode ? 200 : 502;
        });
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: """
            openapi: 3.0.3
            info: {title: Orders, version: "1.0"}
            security: [{bearerAuth: []}]
            components:
              securitySchemes:
                bearerAuth: {type: http, scheme: bearer}
            paths:
              /orders:
                get:
                  responses: {"200": {description: ok, content: {application/json: {schema: {type: object}}}}}
            """);
        var environmentUrl = $"/api/projects/{projectId}/environment";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(environmentUrl, new
            { baseUrl, kind = "Staging", requestTimeoutSeconds = 5, verifyTls = true, authorized = true, dependencyUrl = baseUrl })).StatusCode);
        simulatorUrl = $"/api/simulator/{(await client.GetFromJsonAsync<GetEnvironment.Response>(environmentUrl, Json))!.Target!.SimulatorToken}";
        var empty = scenarios.Single(s => s.Type == ScenarioType.EmptyResponse).Id;
        var malformed = scenarios.Single(s => s.Type == ScenarioType.MalformedJson).Id;
        await SetParametersAsync(client, projectId, empty, new { path = "dependency" });
        await SetParametersAsync(client, projectId, malformed, new { variant = "invalidSyntax", path = "dependency" });
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        async Task<(Backend.Domain.Entities.ScenarioExecution, JsonElement Log, List<ResilienceFindingOutcome>)> RunAsync(Guid scenario)
        {
            var runId = await CreateRunAsync(client, projectId, [scenario]);
            Assert.True(await executor.TickAsync(CancellationToken.None));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
            var log = execution.Observations.Single(o => o.Metadata.RootElement.GetProperty("phase").GetString() == "fault")
                .Metadata.RootElement.GetProperty("dependencyCalls");
            return (execution, log, await db.ResilienceFindings.AsNoTracking().Where(f => f.ScenarioExecutionId == execution.Id)
                .Select(f => f.Outcome).ToListAsync());
        }

        // The dependency was still answering when the target gave up: the call counts, so the fault was met, but the
        // target never got the emptied answer.
        var (slow, slowLog, _) = await RunAsync(empty);
        Assert.Equal(ScenarioExecutionStatus.Completed, slow.Status);
        Assert.Equal(1, slowLog.GetProperty("total").GetInt32());
        Assert.False(Assert.Single(slowLog.GetProperty("calls").EnumerateArray().ToList()).GetProperty("injected").GetBoolean());

        // A 204 can carry no body, so none is made up for it (Kestrel would throw; TestServer would not): it is passed
        // on as it is, and the fault changed nothing.
        dependencyPath = "nocontent";
        var (noContent, noContentLog, findings) = await RunAsync(malformed);
        Assert.Equal(ScenarioExecutionStatus.Completed, noContent.Status);
        Assert.Equal(200, noContent.Observations.Single(o => o.Metadata.RootElement.GetProperty("phase").GetString() == "fault").UpstreamStatusCode);
        Assert.False(Assert.Single(noContentLog.GetProperty("calls").EnumerateArray().ToList()).GetProperty("injected").GetBoolean());
        Assert.Equal([ResilienceFindingOutcome.NotApplicable], findings);
    }

    [Fact]
    public void Dependency_call_log_keeps_the_first_calls_with_short_paths_and_counts_every_one()
    {
        var log = new DependencySimulator.CallLog();
        Parallel.For(0, DependencySimulator.CallLog.MaxCalls + 50, i => log.Add(i, "GET", "/" + new string('a', 10_000), injected: true));

        Assert.Equal(DependencySimulator.CallLog.MaxCalls + 50, log.Total);
        Assert.Equal(DependencySimulator.CallLog.MaxCalls, log.Calls.Count());
        Assert.All(log.Calls, call => Assert.Equal(DependencySimulator.CallLog.MaxPathLength, call.Path.Length));
    }

    [Fact]
    public async Task Auth_expiry_is_skipped_when_no_credential_is_stored()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/projects/{projectId}/environment/credentials/bearerAuth")).StatusCode);
        var expiry = scenarios.Single(s => s.Path == "/echo" && s.Type == ScenarioType.AuthExpiry).Id;
        var runId = await CreateRunAsync(client, projectId, [expiry]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().SingleAsync(e => e.TestRunId == runId);
        Assert.Equal((ScenarioExecutionStatus.Skipped, RunExecutor.NoCredential), (execution.Status, execution.FailureReason));
        Assert.DoesNotContain(received, r => r.Path == "/v1/echo");
    }

    [Fact]
    public async Task Auth_expiry_sends_the_stored_expired_and_forbidden_credentials_and_judges_an_answered_forbidden_one()
    {
        const string expiredToken = "expired-token-0001", viewerToken = "viewer-token-0002";
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var credential = $"/api/projects/{projectId}/environment/credentials/bearerAuth";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"{credential}/expired", new { secret = expiredToken })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"{credential}/forbidden", new { secret = viewerToken })).StatusCode);
        var expired = scenarios.Single(s => s.Path == "/orders/{id}" && s.Type == ScenarioType.AuthExpiry).Id;
        var forbidden = scenarios.Single(s => s.Path == "/echo" && s.Type == ScenarioType.AuthExpiry).Id;
        await SetParametersAsync(client, projectId, forbidden, new { credential = "forbidden" });
        var runId = await CreateRunAsync(client, projectId, [expired, forbidden]);

        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));

        // Each faulted request carried the stored extra; the three baseline samples and the recovery kept the valid token.
        Assert.Equal([$"Bearer {Token}", $"Bearer {Token}", $"Bearer {Token}", $"Bearer {expiredToken}", $"Bearer {Token}"],
            received.Where(r => r.Path == "/v1/orders/7").Select(r => r.Authorization).Take(5));
        Assert.Equal([$"Bearer {Token}", $"Bearer {Token}", $"Bearer {Token}", $"Bearer {viewerToken}", $"Bearer {Token}"],
            received.Where(r => r.Path == "/v1/echo").Select(r => r.Authorization));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations)
            .Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);
        string? Sent(Guid scenario) => executions[scenario].Observations.Single(o => o.Metadata.RootElement.GetProperty("phase").GetString() == "fault")
            .Metadata.RootElement.GetProperty("sent").GetString();
        Assert.Equal(("expired", "forbidden"), (Sent(expired), Sent(forbidden)));
        // The stored extras are secrets: never kept in the evidence.
        Assert.All(executions.Values.SelectMany(e => e.Observations), o =>
            Assert.DoesNotContain(viewerToken, o.Metadata.RootElement.GetRawText()));

        // The target answers everyone, so the account without access got its data: a Critical failure with its own fix.
        var finding = await db.ResilienceFindings.AsNoTracking().SingleAsync(f => f.ScenarioExecutionId == executions[forbidden].Id);
        Assert.Equal((ResilienceFindingOutcome.Failed, RecommendationSeverity.Critical), (finding.Outcome, finding.Severity));
        var advice = await db.Recommendations.AsNoTracking().SingleAsync(r => r.ResilienceFindingId == finding.Id);
        Assert.Equal(Recommender.For(Evaluator.Problem.AnsweredWithoutAccess).Title, advice.Title);
    }

    [Fact]
    public void Corrupted_bodies_are_broken_the_way_each_variant_says()
    {
        const string body = """{"id":7,"name":"book","tags":[true,null]}""";
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(FaultInjector.Corrupt("truncated", body)));
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(FaultInjector.Corrupt("invalidSyntax", body)));
        // Still JSON with the same shape, but no scalar keeps its type.
        Assert.Equal("""{"id":"7","name":0,"tags":["true","null"]}""", FaultInjector.Corrupt("wrongTypes", body));
        // A body that is not JSON can only be cut.
        Assert.Equal("<ht", FaultInjector.Corrupt("wrongTypes", "<html>"));
    }

    [Fact]
    public async Task Sends_a_fresh_idempotency_key_instead_of_the_spec_example_on_every_request()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var latency = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, latency, new { delayMs = 0 });
        await CreateRunAsync(client, projectId, [latency]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        // Baseline and fault each carry their own key, so the target can't answer the fault from its replay store.
        var keys = received.Where(r => r.Method == "POST").Select(r => r.IdempotencyKey).ToList();
        Assert.Equal(2, keys.Count);
        Assert.All(keys, key => Assert.True(Guid.TryParse(key, out _)));
        Assert.NotEqual(keys[0], keys[1]);
        // The evidence shows the key each request was sent with.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.HttpObservations.AsNoTracking().OrderBy(o => o.AttemptNo).Select(o => o.CorrelationId.ToString()).ToListAsync();
        Assert.Equal(keys, stored);
    }

    [Fact]
    public async Task A_vendor_prefixed_idempotency_key_header_gets_fresh_and_shared_keys_too()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var spec = Spec.Replace("name: Idempotency-Key", "name: X-Idempotency-Key");
        Assert.NotEqual(Spec, spec);
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var latency = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.Latency).Id;
        var duplicate = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.DuplicateRequest).Id;
        await SetParametersAsync(client, projectId, latency, new { delayMs = 0 });
        await CreateRunAsync(client, projectId, [latency, duplicate]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        // Baseline and fault get a fresh key each; the generator saw the header, so the two copies share one.
        var keys = received.Where(r => r.Method == "POST").Select(r => r.IdempotencyKey).ToList();
        Assert.Equal(4, keys.Count);
        Assert.All(keys, key => Assert.True(Guid.TryParse(key, out _)));
        Assert.Equal(3, keys.Distinct().Count());

        // A second key header from the environment shares the copies' key too, instead of a fresh one per copy.
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/projects/{projectId}/environment/headers",
            new { name = "Idempotency-Key", value = "env-key", secret = false, appliesTo = new[] { "POST /orders" } })).StatusCode);
        await CreateRunAsync(client, projectId, [duplicate]);
        Assert.True(await executor.TickAsync(CancellationToken.None));
        var copies = received.Where(r => r.Method == "POST").Skip(4).Select(r => r.IdempotencyKey).ToList();
        Assert.Equal(2, copies.Count);
        Assert.True(Guid.TryParse(copies[0], out _));
        Assert.Single(copies.Distinct());
    }

    [Fact]
    public async Task A_required_idempotency_key_header_needs_no_example()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var spec = Spec.Replace(", example: spec-key", "");
        Assert.NotEqual(Spec, spec);
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var latency = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, latency, new { delayMs = 0 });
        await CreateRunAsync(client, projectId, [latency]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        var keys = received.Where(r => r.Method == "POST").Select(r => r.IdempotencyKey).ToList();
        Assert.Equal(2, keys.Count);
        Assert.All(keys, key => Assert.True(Guid.TryParse(key, out _)));
    }

    [Fact]
    public async Task Form_bodies_are_encoded_and_the_run_is_scored()
    {
        const string spec = """
            openapi: 3.0.3
            info: {title: Forms, version: "1.0"}
            security: [{bearerAuth: []}]
            components: {securitySchemes: {bearerAuth: {type: http, scheme: bearer}}}
            paths:
              /login:
                post:
                  requestBody: {required: true, content: {application/x-www-form-urlencoded: {schema: {type: object, required: [username]}}}}
                  responses: {"200": {description: ok}}
              /profile:
                post:
                  requestBody:
                    required: true
                    content:
                      multipart/form-data:
                        schema: {type: object, properties: {photo: {type: string, format: binary}, scans: {type: array, items: {type: string, format: binary}}}}
                        example: {name: "Zoë", photo: cat.png, scans: [a.pdf, b.pdf], tags: [a, b], address: {city: Cebu}, nickname: null}
                  responses: {"200": {description: ok}}
            """;
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        // A global Content-Type must not relabel the form.
        (await client.PostAsJsonAsync($"/api/projects/{projectId}/environment/headers",
            new { name = "Content-Type", value = "application/json" })).EnsureSuccessStatusCode();
        var login = scenarios.Single(s => s.Path == "/login" && s.Type == ScenarioType.TimeoutDrop);
        var profile = scenarios.Single(s => s.Path == "/profile" && s.Type == ScenarioType.DuplicateRequest);
        (await client.PutAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{login.EndpointId}/test-values",
            new { body = new { username = "ana & co", password = "p=1+2", scope = new[] { "read", "write" }, age = 30, admin = false } }))
            .EnsureSuccessStatusCode();
        // A read-back template reads the fields, not the encoded body.
        (await client.PatchAsJsonAsync($"/api/projects/{projectId}/scenarios/{profile.Id}", new
        {
            invariants = new object[]
            {
                new { type = "MaxRecordsAfterDuplicates", @params = new { max = 2 }, readBack = new { method = "GET", path = "/list?city={{request.body.address.city}}" } }
            }
        })).EnsureSuccessStatusCode();
        var runId = await CreateRunAsync(client, projectId, [login.Id, profile.Id]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        // PostgreSQL's jsonb orders the saved fields by the length of their names.
        var logins = received.Where(r => r.Path == "/v1/login" && r.Body.Length > 0).ToList();
        Assert.NotEmpty(logins);
        Assert.All(logins, r => Assert.Equal((FormBody.UrlEncoded, "age=30&admin=false&scope=read&scope=write&password=p%3D1%2B2&username=ana+%26+co"),
            (r.ContentType, r.Body)));
        var profiles = received.Where(r => r.Path == "/v1/profile").ToList();
        Assert.Equal(2, profiles.Count);
        Assert.All(profiles, r =>
        {
            Assert.StartsWith("multipart/form-data; boundary=", r.ContentType);
            var boundary = r.ContentType!.Split("boundary=")[1];
            string Part(string name, string value, string type = "") =>
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n{type}\r\n{value}\r\n";
            Assert.Equal(Part("name", "Zoë") + Part("tags", "a") + Part("tags", "b")
                + Part("address", "{\"city\":\"Cebu\"}", "Content-Type: application/json\r\n") + $"--{boundary}--\r\n",
                r.Body.Replace("{\"city\": \"Cebu\"}", "{\"city\":\"Cebu\"}"));
        });
        Assert.Equal("?city=Cebu", Assert.Single(received, r => r.Path == "/v1/list").Query);

        await using var scope = factory.Services.CreateAsyncScope();
        var run = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        Assert.Equal(TestRunStatus.Completed, run.Status);
        Assert.NotNull(run.ResilienceScore);
    }

    [Fact]
    public async Task Examples_that_FastAPI_writes_are_sent()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: ApiSpecEndpointTests.FastApi);
        await CreateRunAsync(client, projectId, scenarios.Where(s => s.Type == ScenarioType.TimeoutDrop).Select(s => s.Id).ToList());

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        // The dropped requests may arrive without their body.
        Assert.Equal(["/v1/notes {\"text\":\"hello\"}", "/v1/orders/7 {\"item\":\"keyboard\",\"quantity\":2}"],
            received.Where(r => r.Body.Length > 0).Select(r => $"{r.Path} {string.Concat(r.Body.Where(c => !char.IsWhiteSpace(c)))}").Distinct().Order());
    }

    [Fact]
    public async Task Saved_test_values_fill_what_the_spec_lacks_and_the_run_keeps_its_snapshot()
    {
        const string spec = """
            openapi: 3.0.3
            info: {title: Widgets, version: "1.0"}
            security: [{bearerAuth: []}]
            components:
              securitySchemes:
                bearerAuth: {type: http, scheme: bearer}
              schemas:
                Widget: {type: object, required: [name], properties: {name: {type: string}}}
            paths:
              /items/{sku}:
                get:
                  parameters: [{name: sku, in: path, required: true, schema: {type: string}}]
                  responses: {"200": {description: ok}}
              /widgets:
                post:
                  requestBody: {required: true, content: {application/json: {schema: {$ref: "#/components/schemas/Widget"}}}}
                  responses: {"201": {description: created}}
            """;
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var endpoints = (await client.GetFromJsonAsync<Backend.Features.ApiSpecs.GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints;
        async Task SaveAsync(string path, object values) => Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(
            $"/api/projects/{projectId}/spec/endpoints/{endpoints.Single(e => e.Path == path).Id}/test-values", values)).StatusCode);
        await SaveAsync("/items/{sku}", new { parameters = new Dictionary<string, string> { ["path:sku"] = "abc-1" } });
        await SaveAsync("/widgets", new { body = new { name = "saved" } });
        var item = scenarios.Single(s => s.Path == "/items/{sku}" && s.Type == ScenarioType.Latency).Id;
        var widget = scenarios.Single(s => s.Path == "/widgets" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, item, new { delayMs = 0 });
        await SetParametersAsync(client, projectId, widget, new { delayMs = 0 });
        await CreateRunAsync(client, projectId, [item, widget]);
        // Edited after the run was created: the run still sends what it was created with.
        await SaveAsync("/items/{sku}", new { parameters = new Dictionary<string, string> { ["path:sku"] = "later" } });

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        Assert.All(received.Where(r => r.Method == "GET" && r.Path.Contains("/items/")),
            r => Assert.Equal("/v1/items/abc-1", r.Path));
        Assert.Contains(received, r => r.Path.Contains("/items/"));
        var posts = received.Where(r => r.Method == "POST").ToList();
        Assert.Equal(2, posts.Count);
        Assert.All(posts, r => Assert.Equal(("application/json", "saved"), (r.ContentType, JsonDocument.Parse(r.Body).RootElement.GetProperty("name").GetString())));
    }

    [Fact]
    public async Task An_optional_query_parameter_is_sent_on_every_request_once_a_value_is_saved()
    {
        const string spec = """
            openapi: 3.0.3
            info: {title: Pets, version: "1.0"}
            security: [{bearerAuth: []}]
            components: {securitySchemes: {bearerAuth: {type: http, scheme: bearer}}}
            paths:
              /pets:
                get:
                  parameters:
                    - {name: status, in: query, example: available, schema: {type: string}}
                    - {name: page, in: query, example: 1, schema: {type: integer}}
                  responses: {"200": {description: ok}}
            """;
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var latency = scenarios.Single(s => s.Type == ScenarioType.Latency);
        await SetParametersAsync(client, projectId, latency.Id, new { delayMs = 0 });
        var ids = scenarios.Where(s => s.Type is ScenarioType.Latency or ScenarioType.TimeoutDrop or ScenarioType.AuthExpiry)
            .Select(s => s.Id).ToList();
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        async Task<List<Received>> RunAsync()
        {
            received.Clear();
            await CreateRunAsync(client, projectId, ids);
            Assert.True(await executor.TickAsync(CancellationToken.None));
            return received.Where(r => r.Path == "/v1/pets").ToList();
        }

        // Without a saved value the spec's examples are not sent.
        var before = await RunAsync();
        Assert.NotEmpty(before);
        Assert.All(before, r => Assert.Equal("", r.Query));

        (await client.PutAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{latency.EndpointId}/test-values",
            new { parameters = new Dictionary<string, string> { ["query:status"] = "sold & gone" } })).EnsureSuccessStatusCode();
        var after = await RunAsync();
        Assert.Equal(before.Count, after.Count);
        Assert.All(after, r => Assert.Equal("?status=sold%20%26%20gone", r.Query));
    }

    [Fact]
    public async Task A_global_header_replaces_the_specs_own_and_a_non_ascii_header_value_fails_the_scenario()
    {
        const string spec = """
            openapi: 3.0.3
            info: {title: Tenants, version: "1.0"}
            security: [{bearerAuth: []}]
            components:
              securitySchemes:
                bearerAuth: {type: http, scheme: bearer}
            paths:
              /tenants:
                get:
                  parameters: [{name: X-Tenant-Id, in: header, required: true, schema: {type: string, example: demo}}]
                  responses: {"200": {description: ok}}
              /people:
                get:
                  parameters: [{name: X-User-Name, in: header, required: true, schema: {type: string, example: José}}]
                  responses: {"200": {description: ok}}
              /branches:
                get:
                  parameters: [{name: X-Tenant-Id, in: header, required: true, schema: {type: string, example: Zoë}}]
                  responses: {"200": {description: ok}}
            """;
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        // Another case than the spec's: header names are case-insensitive.
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/projects/{projectId}/environment/headers",
            new { name = "x-tenant-id", value = "t-01", secret = false })).StatusCode);
        var tenants = scenarios.Single(s => s.Path == "/tenants" && s.Type == ScenarioType.Latency).Id;
        var people = scenarios.Single(s => s.Path == "/people" && s.Type == ScenarioType.Latency).Id;
        var branches = scenarios.Single(s => s.Path == "/branches" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, tenants, new { delayMs = 0 });
        await SetParametersAsync(client, projectId, people, new { delayMs = 0 });
        await SetParametersAsync(client, projectId, branches, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [tenants, people, branches]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        // One value, the global one, rather than both merged into "demo,t-01".
        var sent = received.Where(r => r.Path == "/v1/tenants").ToList();
        Assert.NotEmpty(sent);
        Assert.All(sent, r => Assert.Equal("t-01", r.Tenant));
        // The spec's "Zoë" is never sent, so it can't fail the scenario: the global value goes out instead.
        var branchRequests = received.Where(r => r.Path == "/v1/branches").ToList();
        Assert.NotEmpty(branchRequests);
        Assert.All(branchRequests, r => Assert.Equal("t-01", r.Tenant));
        // The client can't send "José", so nothing goes out and the runner, not the target, is blamed.
        Assert.DoesNotContain(received, r => r.Path == "/v1/people");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().SingleAsync(e => e.TestRunId == runId && e.ScenarioId == people);
        Assert.Equal((ScenarioExecutionStatus.Failed, "The X-User-Name header value must be printable ASCII. Change it in the endpoint's test values."),
            (execution.Status, execution.FailureReason));
    }

    [Fact]
    public async Task A_run_whose_every_scenario_ran_is_scored()
    {
        using var listener = StartTarget(new ConcurrentQueue<Received>(), out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        Guid Pick(string method, string path, ScenarioType type) =>
            scenarios.Single(s => s.HttpMethod == method && s.Path == path && s.Type == type).Id;
        var latency = Pick("GET", "/orders/{id}", ScenarioType.Latency);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/projects/{projectId}/scenarios/{latency}",
            new { parameters = new { delayMs = 10 } })).StatusCode);
        var runId = await CreateRunAsync(client, projectId,
            [latency, Pick("GET", "/orders/{id}", ScenarioType.TimeoutDrop), Pick("POST", "/orders", ScenarioType.DuplicateRequest)]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var run = await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        // The Timeout / Drop finding passed; Latency and the duplicate request were Inconclusive, so they are left out of
        // the score and show up as missing evidence instead.
        Assert.Equal((TestRunStatus.Completed, 100m, 33.33m, "1.0"), (run.Status, run.ResilienceScore, run.EvidenceCoverage, run.ScoringVersion));
        var categories = run.CategoryScores!.Deserialize<List<Scorer.CategoryScore>>(JsonSerializerOptions.Web)!;
        Assert.Equal(8, categories.Count);
        Assert.Equal(new Scorer.CategoryScore(ScoringCategory.Timeout, 20, 100m, 2, 1), categories.Single(c => c.Category == ScoringCategory.Timeout));
        Assert.Equal(new Scorer.CategoryScore(ScoringCategory.Idempotency, 10, null, 1, 1), categories.Single(c => c.Category == ScoringCategory.Idempotency));
        // Categories are stored by name.
        Assert.Equal("Timeout", run.CategoryScores!.RootElement[0].GetProperty("category").GetString());

        // Only the endpoint with scored findings gets an endpoint score.
        var endpoint = await db.EndpointResults.AsNoTracking().Include(r => r.Endpoint).SingleAsync(r => r.TestRunId == runId);
        Assert.Equal(("/orders/{id}", 100m), (endpoint.Endpoint.Path, endpoint.OverallScore));
        Assert.Equal(8, endpoint.Evidence.RootElement.GetArrayLength());

        // The project page shows the score and its breakdown.
        var project = await client.GetFromJsonAsync<Backend.Features.Projects.GetProject.Response>($"/api/projects/{projectId}", Json);
        Assert.Equal((runId, 100m), (project!.Latest!.RunId, project.Latest.Score));
        Assert.Equal(100m, project.Latest.Breakdown!.Single(c => c.Category == ScoringCategory.Timeout).Score);
    }

    // Score validation (PROJECT.md 14.4): the same scenarios against the same target score the same.
    [Fact]
    public async Task Repeated_runs_against_the_same_target_get_the_same_score()
    {
        using var listener = StartTarget(new ConcurrentQueue<Received>(), out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var picked = await PickValidationSetAsync(client, projectId, scenarios);

        var first = await RunAndReadAsync(factory, client, projectId, picked);
        // Mixed outcomes, so the comparison covers more than one kind: the drops pass, and the expired credential is
        // accepted, which fails.
        Assert.NotNull(first.Score);
        Assert.Contains(first.Findings, f => f.Outcome == ResilienceFindingOutcome.Passed);
        Assert.Contains(first.Findings, f => f.Outcome == ResilienceFindingOutcome.Failed);
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var again = await RunAndReadAsync(factory, client, projectId, picked);
            Assert.Equal((first.Score, first.Coverage), (again.Score, again.Coverage));
            Assert.Equal(first.Categories, again.Categories);
            Assert.Equal(first.Findings, again.Findings);
        }
    }

    // Score validation (PROJECT.md 14.4): a target that handles one fault worse scores lower, in that
    // fault's category only, and the drop traces to the one finding that changed.
    [Fact]
    public async Task A_target_that_breaks_after_a_dropped_request_scores_lower_in_timeout_only()
    {
        using var healthyTarget = StartTarget(new ConcurrentQueue<Received>(), out var healthyUrl);
        var orders = 0;
        // POST /orders answers its baseline, then 500 to everything after: the write endpoint broke on the dropped request.
        using var brokenTarget = StartTarget(new ConcurrentQueue<Received>(), out var brokenUrl,
            () => Task.FromResult(Interlocked.Increment(ref orders) == 1 ? 201 : 500));
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (healthyProject, healthyScenarios) = await SetUpAsync(client, healthyUrl);
        var (brokenProject, brokenScenarios) = await SetUpAsync(client, brokenUrl);

        var healthy = await RunAndReadAsync(factory, client, healthyProject, await PickValidationSetAsync(client, healthyProject, healthyScenarios));
        var broken = await RunAndReadAsync(factory, client, brokenProject, await PickValidationSetAsync(client, brokenProject, brokenScenarios));

        Assert.True(broken.Score < healthy.Score, $"{broken.Score} is not below {healthy.Score}");
        Assert.Equal(healthy.Coverage, broken.Coverage);
        Scorer.CategoryScore TimeoutOf(RunResult run) => run.Categories.Single(c => c.Category == ScoringCategory.Timeout);
        Assert.Equal((100m, 50m), (TimeoutOf(healthy).Score, TimeoutOf(broken).Score));
        Assert.Equal(healthy.Categories.Where(c => c.Category != ScoringCategory.Timeout),
            broken.Categories.Where(c => c.Category != ScoringCategory.Timeout));
        Assert.Equal(healthy.Findings.Count, broken.Findings.Count);
        var changed = healthy.Findings.Zip(broken.Findings).Where(pair => pair.First != pair.Second).ToList();
        var (before, after) = Assert.Single(changed);
        Assert.Equal(("POST /orders TimeoutDrop", ResilienceFindingOutcome.Passed, ResilienceFindingOutcome.Failed),
            (before.Scenario, before.Outcome, after.Outcome));
    }

    private sealed record RunResult(
        decimal? Score, decimal? Coverage, List<Scorer.CategoryScore> Categories,
        List<(string Scenario, ResiliencePattern Pattern, ResilienceFindingOutcome Outcome, RecommendationSeverity Severity)> Findings);

    // The scenarios the score validation runs, by id, each with a label that is the same in every project.
    private static async Task<Dictionary<Guid, string>> PickValidationSetAsync(HttpClient client, Guid projectId, List<GetScenarios.Row> scenarios)
    {
        var picked = new[]
        {
            ("GET", "/orders/{id}", ScenarioType.Latency), ("GET", "/orders/{id}", ScenarioType.TimeoutDrop),
            ("POST", "/orders", ScenarioType.TimeoutDrop), ("GET", "/orders/{id}", ScenarioType.AuthExpiry)
        }.ToDictionary(
            pick => scenarios.Single(s => s.HttpMethod == pick.Item1 && s.Path == pick.Item2 && s.Type == pick.Item3).Id,
            pick => $"{pick.Item1} {pick.Item2} {pick.Item3}");
        await SetParametersAsync(client, projectId, picked.Single(p => p.Value.EndsWith("Latency")).Key, new { delayMs = 10 });
        return picked;
    }

    private static async Task<RunResult> RunAndReadAsync(
        BackendFactory factory, HttpClient client, Guid projectId, Dictionary<Guid, string> scenarios)
    {
        var runId = await CreateRunAsync(client, projectId, scenarios.Keys.ToList());
        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var run = await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        Assert.Equal(TestRunStatus.Completed, run.Status);
        var findings = await db.ResilienceFindings.AsNoTracking().Where(f => f.TestRunId == runId)
            .Select(f => new { f.ScenarioExecution!.ScenarioId, f.Pattern, f.Outcome, f.Severity }).ToListAsync();
        return new(run.ResilienceScore, run.EvidenceCoverage,
            run.CategoryScores!.Deserialize<List<Scorer.CategoryScore>>(JsonSerializerOptions.Web)!,
            findings.Select(f => (scenarios[f.ScenarioId], f.Pattern, f.Outcome, f.Severity))
                .OrderBy(f => f.Item1).ThenBy(f => f.Pattern).ToList());
    }

    [Fact]
    public async Task Runs_cancelled_while_queued_never_start_and_their_scenarios_are_skipped()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var runId = await CreateRunAsync(client, projectId,
            scenarios.Where(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}").Select(s => s.Id).ToList());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/projects/{projectId}/runs/{runId}/cancel", null)).StatusCode);
        var probes = received.Count;

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.False(await executor.TickAsync(CancellationToken.None));

        var run = (await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json))!;
        Assert.Equal((TestRunStatus.Cancelled, 0, run.TotalScenarios), (run.Status, run.CompletedScenarios, run.SkippedScenarios));
        Assert.Null(run.StartedAt);
        Assert.Equal(probes, received.Count);
    }

    [Fact]
    public async Task Records_held_requests_cut_off_bodies_and_each_idempotency_key_mode()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, requestTimeoutSeconds: 1);

        Guid Pick(string method, string path, ScenarioType type) =>
            scenarios.Single(s => s.HttpMethod == method && s.Path == path && s.Type == type).Id;
        var hold = Pick("GET", "/orders/{id}", ScenarioType.TimeoutDrop);
        var cut = Pick("GET", "/stream", ScenarioType.Latency);
        var duplicate = Pick("POST", "/orders", ScenarioType.DuplicateRequest);
        await SetParametersAsync(client, projectId, hold, new { mode = "hold" });
        await SetParametersAsync(client, projectId, cut, new { delayMs = 0 });
        await SetParametersAsync(client, projectId, duplicate, new { copies = 3, key = "different", delayMs = 0 });
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/projects/{projectId}/environment/headers",
            new { name = "Content-Type", value = "application/vnd.api+json", secret = false, appliesTo = new[] { "POST /orders" } })).StatusCode);
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        var first = await CreateRunAsync(client, projectId, [hold, cut, duplicate]);
        Assert.True(await executor.TickAsync(CancellationToken.None));
        await SetParametersAsync(client, projectId, duplicate, new { copies = 2, key = "none", delayMs = 0 });
        var second = await CreateRunAsync(client, projectId, [duplicate]);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations)
            .Where(e => e.TestRunId == first).ToDictionaryAsync(e => e.ScenarioId);
        Assert.All(executions.Values, e => Assert.Equal(ScenarioExecutionStatus.Completed, e.Status));

        // Three baseline samples, then the request held open past the 1 s timeout, then the recovery request.
        Assert.Equal([ObservationOutcomeType.Forwarded, ObservationOutcomeType.Forwarded, ObservationOutcomeType.Forwarded,
                ObservationOutcomeType.Timeout, ObservationOutcomeType.Forwarded],
            executions[hold].Observations.OrderBy(o => o.AttemptNo).Select(o => o.OutcomeType));

        // A body the target cuts off is the target's behaviour, recorded with its status, not a runner error.
        Assert.Equal(4, executions[cut].Observations.Count);
        Assert.All(executions[cut].Observations, o => Assert.Equal(
            (ObservationOutcomeType.Forwarded, 200, "The target closed the connection before the response body ended."),
            (o.OutcomeType, o.UpstreamStatusCode ?? 0, o.ErrorType)));

        // "different": one key per copy, sent as the Idempotency-Key, with the global Content-Type on the body.
        var keys = executions[duplicate].Observations.Select(o => o.CorrelationId).ToList();
        Assert.Equal(3, keys.Distinct().Count(key => key is not null));
        var posts = received.Where(r => r.Method == "POST").ToList();
        Assert.Equal(5, posts.Count);
        Assert.Equal(keys.Select(key => key.ToString()).Order(), posts.Take(3).Select(p => p.IdempotencyKey).Order());
        Assert.All(posts, post => Assert.Equal("application/vnd.api+json", post.ContentType));

        // "none": no key at all.
        var unkeyed = await db.HttpObservations.AsNoTracking().Where(o => o.ScenarioExecution.TestRunId == second).ToListAsync();
        Assert.Equal(2, unkeyed.Count);
        Assert.All(unkeyed, o => Assert.Null(o.CorrelationId));
        Assert.All(posts.Skip(3), post => Assert.Null(post.IdempotencyKey));
    }

    [Fact]
    public async Task Runs_whose_environment_moved_to_another_host_fail_without_sending_anything()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var runId = await CreateRunAsync(client, projectId,
            scenarios.Where(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}").Select(s => s.Id).ToList());

        // Moved while the run is queued: the old secret is cleared and a new one entered for the new host.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment",
            new { baseUrl = "http://127.0.0.2:9/v1", kind = "Staging", requestTimeoutSeconds = 5, verifyTls = true, authorized = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment/credentials/bearerAuth",
            new { authType = "Bearer", secret = "new-host-token" })).StatusCode);
        var sent = received.Count;

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        var run = (await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json))!;
        Assert.Equal((TestRunStatus.Failed, run.TotalScenarios), (run.Status, run.SkippedScenarios));
        Assert.Contains("another host", run.FailureMessage);
        Assert.Equal(sent, received.Count);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.HttpObservations.AnyAsync(o => o.ScenarioExecution.TestRunId == runId));
    }

    [Fact]
    public async Task Runs_authenticate_with_the_schemes_of_their_own_spec()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var latency = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, latency, new { delayMs = 0 });
        await CreateRunAsync(client, projectId, [latency]);

        // Re-imported while the run is queued, with the scheme renamed: the active spec no longer has bearerAuth.
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec",
            new { source = "Paste", content = Spec.Replace("bearerAuth", "tokenAuth") })).StatusCode);
        var sent = received.Count;

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        var requests = received.Skip(sent).ToList();
        Assert.Equal(4, requests.Count);
        Assert.All(requests, r => Assert.Equal($"Bearer {Token}", r.Authorization));
    }

    [Fact]
    public async Task Recovery_fails_runs_and_scenarios_left_running()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var runId = await CreateRunAsync(client, projectId,
            scenarios.Where(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}").Select(s => s.Id).ToList());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // What a stopped process leaves behind: the run and its first scenario Running.
        await db.TestRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, TestRunStatus.Running));
        await db.ScenarioExecutions.Where(e => e.TestRunId == runId && e.SequenceNo == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ScenarioExecutionStatus.Running));
        var sent = received.Count;

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        await executor.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (await db.ScenarioExecutions.AnyAsync(e => e.TestRunId == runId
                       && (e.Status == ScenarioExecutionStatus.Queued || e.Status == ScenarioExecutionStatus.Running)))
            {
                Assert.True(DateTime.UtcNow < deadline, "Recovery did not finish the run's scenarios.");
                await Task.Delay(100);
            }
        }
        finally
        {
            await executor.StopAsync(CancellationToken.None);
        }

        var run = (await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json))!;
        Assert.Equal((TestRunStatus.Failed, "The runner stopped before this run finished."), (run.Status, run.FailureMessage));
        var executions = await db.ScenarioExecutions.AsNoTracking().Where(e => e.TestRunId == runId).OrderBy(e => e.SequenceNo).ToListAsync();
        Assert.Equal((ScenarioExecutionStatus.Failed, "The runner stopped during this scenario."),
            (executions[0].Status, executions[0].FailureReason));
        Assert.All(executions.Skip(1), e => Assert.Equal(ScenarioExecutionStatus.Skipped, e.Status));
        Assert.Equal(sent, received.Count);
    }

    [Fact]
    public async Task A_connection_reset_mid_body_is_recorded_as_the_targets_cut_off_response()
    {
        using var listener = StartRawTarget(out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var cut = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/stream" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, cut, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [cut]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
        Assert.Equal((ScenarioExecutionStatus.Completed, 4), (execution.Status, execution.Observations.Count));
        Assert.All(execution.Observations, o => Assert.Equal(
            (ObservationOutcomeType.Forwarded, 200, "The target closed the connection before the response body ended."),
            (o.OutcomeType, o.UpstreamStatusCode ?? 0, o.ErrorType)));
        // The 5 bytes that arrived before the reset are kept as evidence.
        Assert.All(execution.Observations, o => Assert.Equal((5L, "{\"id\""),
            (o.ResponseBytes ?? 0, o.Metadata.RootElement.GetProperty("body").GetString())));
    }

    [Fact]
    public async Task Operations_needing_several_schemes_get_every_credential_or_none()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        // One requirement with two schemes: the bearer token and an app key in the query, both needed together.
        var spec = Spec
            .Replace("security: [{bearerAuth: []}]", "security: [{bearerAuth: [], appKey: []}]")
            .Replace("bearerAuth: {type: http, scheme: bearer}",
                "bearerAuth: {type: http, scheme: bearer}\n    appKey: {type: apiKey, in: query, name: app_key}")
            .Replace("schema: {type: integer, example: 7}}]",
                "schema: {type: integer, example: 7}}, {name: fields, in: query, required: true, schema: {type: string, example: all}}]");
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var order = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, order, new { delayMs = 0 });
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        List<Received> Orders(int skip) => received.Skip(skip).Where(r => r.Path == "/v1/orders/7").ToList();

        // Only the bearer token is stored: half a requirement is not sent at all.
        var sent = received.Count;
        await CreateRunAsync(client, projectId, [order]);
        Assert.True(await executor.TickAsync(CancellationToken.None));
        var partial = Orders(sent);
        Assert.Equal(4, partial.Count);
        Assert.All(partial, r => Assert.Equal(((string?)null, "?fields=all"), (r.Authorization, r.Query)));

        // With both stored, both go out, and the key joins the operation's own query instead of replacing it.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment/credentials/appKey",
            new { authType = "ApiKey", secret = "app-key-0123456789" })).StatusCode);
        sent = received.Count;
        await CreateRunAsync(client, projectId, [order]);
        Assert.True(await executor.TickAsync(CancellationToken.None));
        var full = Orders(sent);
        Assert.Equal(4, full.Count);
        Assert.All(full, r => Assert.Equal(($"Bearer {Token}", "?fields=all&app_key=app-key-0123456789"), (r.Authorization, r.Query)));
    }

    [Theory]
    [InlineData("query", "api_key", "api_key")]
    [InlineData("header", "X-Tenant-Id", "x-tenant-id")]
    public async Task An_api_key_the_spec_also_lists_as_a_parameter_is_sent_once_as_the_credential(string location, string scheme, string parameter)
    {
        var spec = $$"""
            openapi: 3.0.3
            info: {title: Pets, version: "1.0"}
            security: [{key: []}]
            components:
              securitySchemes:
                key: {type: apiKey, in: {{location}}, name: {{scheme}} }
                bearerAuth: {type: http, scheme: bearer}
            paths:
              /pets:
                get:
                  parameters:
                    - {name: {{parameter}}, in: {{location}}, required: true, schema: {type: string} }
                    - {name: status, in: query, schema: {type: string} }
                  responses: {"200": {description: ok} }
            """;
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var expiry = scenarios.Single(s => s.Type == ScenarioType.AuthExpiry);
        (await client.PutAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{expiry.EndpointId}/test-values", new
            { parameters = new Dictionary<string, string> { [$"{location}:{parameter}"] = "typed", ["query:status"] = "sold" } })).EnsureSuccessStatusCode();
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        string? Key(Received r) => location == "header" ? r.Tenant : r.Query.Replace("?status=sold", "") is { Length: > 0 } rest ? rest : null;
        string Sent(string value) => location == "header" ? value : $"&api_key={value}";
        async Task<List<string?>> RunAsync()
        {
            received.Clear();
            await CreateRunAsync(client, projectId, [expiry.Id]);
            Assert.True(await executor.TickAsync(CancellationToken.None));
            var pets = received.Where(r => r.Path == "/v1/pets").ToList();
            Assert.All(pets, r => Assert.StartsWith("?status=sold", r.Query));
            return pets.Select(Key).ToList();
        }

        // Without a stored credential the scenario is skipped, so nothing is sent.
        Assert.Empty(await RunAsync());

        (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment/credentials/key",
            new { authType = "ApiKey", secret = "stored-key" })).EnsureSuccessStatusCode();
        var stored = Sent("stored-key");
        Assert.Equal([stored, stored, stored, Sent(FaultInjector.InvalidCredential), stored], await RunAsync());

        await SetParametersAsync(client, projectId, expiry.Id, new { credential = "missing" });
        Assert.Equal([stored, stored, stored, null, stored], await RunAsync());
    }

    [Theory]
    [InlineData("/pets?kind=a", "?kind=a", "?kind=a&status=sold")]
    [InlineData("/pets#list", "", "?status=sold")]
    [InlineData("/pets?kind=a#list", "?kind=a", "?kind=a&status=sold")]
    public async Task Query_parameters_join_a_paths_own_query_and_go_before_its_fragment(string path, string without, string with)
    {
        var spec = $$"""
            openapi: 3.0.3
            info: {title: Pets, version: "1.0"}
            components:
              securitySchemes:
                bearerAuth: {type: http, scheme: bearer}
            paths:
              "{{path}}":
                get:
                  parameters: [{name: status, in: query, schema: {type: string} }]
                  responses: {"200": {description: ok} }
            """;
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl, spec: spec);
        var drop = scenarios.Single(s => s.Type == ScenarioType.TimeoutDrop);
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        async Task<List<string>> RunAsync()
        {
            received.Clear();
            await CreateRunAsync(client, projectId, [drop.Id]);
            Assert.True(await executor.TickAsync(CancellationToken.None));
            return received.Where(r => r.Path == "/v1/pets").Select(r => r.Query).Distinct().ToList();
        }

        Assert.Equal([without], await RunAsync());
        (await client.PutAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{drop.EndpointId}/test-values",
            new { parameters = new Dictionary<string, string> { ["query:status"] = "sold" } })).EnsureSuccessStatusCode();
        Assert.Equal([with], await RunAsync());
    }

    [Fact]
    public async Task Scenarios_whose_requests_never_reach_the_target_are_skipped()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var duplicate = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.DuplicateRequest).Id;
        var runId = await CreateRunAsync(client, projectId, [duplicate]);
        // The target goes down after the run was created. Duplicate requests have no baseline request to notice it.
        listener.Close();

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        var run = (await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json))!;
        Assert.Equal((TestRunStatus.Failed, 1), (run.Status, run.SkippedScenarios));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
        Assert.Equal(ScenarioExecutionStatus.Skipped, execution.Status);
        Assert.StartsWith("The target was unreachable", execution.FailureReason);
        Assert.Equal(2, execution.Observations.Count);
        Assert.All(execution.Observations, o => Assert.Equal(ObservationOutcomeType.ConnectionError, o.OutcomeType));
    }

    [Fact]
    public async Task Stored_responses_never_contain_the_credential()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var echo = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/echo" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, echo, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [echo]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var observations = await db.HttpObservations.AsNoTracking().Where(o => o.ScenarioExecution.TestRunId == runId).ToListAsync();
        Assert.Equal(4, observations.Count);
        // The target echoed the Authorization header in the body and in a response header; neither copy is stored.
        Assert.All(observations, o =>
        {
            var metadata = o.Metadata.RootElement;
            Assert.DoesNotContain(Token, metadata.GetRawText());
            Assert.Equal("{\"authorization\":\"Bearer [redacted]\"}", metadata.GetProperty("body").GetString());
            Assert.Equal("Bearer [redacted]", metadata.GetProperty("headers").GetProperty("X-Echo").GetString());
        });
    }

    [Fact]
    public async Task A_target_that_closes_without_answering_failed_the_experiment_and_got_each_request_once()
    {
        var unanswered = new ConcurrentQueue<string>();
        using var listener = StartRawTarget(out var baseUrl, unanswered);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var silent = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/stream" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, silent, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [silent]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
        // The target was reached, so this is its failure during the experiment, not a skipped scenario.
        Assert.Equal((ScenarioExecutionStatus.Completed, 4), (execution.Status, execution.Observations.Count));
        Assert.All(execution.Observations, o => Assert.Equal(
            (ObservationOutcomeType.Forwarded, (int?)null, "The target accepted the connection but closed it without a valid response."),
            (o.OutcomeType, o.UpstreamStatusCode, o.ErrorType)));
        // One connection per stored request: the empty body kept the HTTP handler from re-sending them on its own.
        Assert.Equal(4, unanswered.Count);
        Assert.All(unanswered, head => Assert.Contains("Content-Length: 0", head));
    }

    [Fact]
    public async Task Short_credentials_are_not_redacted_so_ordinary_values_stay_intact()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        // A one-character credential that is also the order's id.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment/credentials/bearerAuth",
            new { authType = "Bearer", secret = "7" })).StatusCode);
        var order = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, order, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [order]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var observations = await db.HttpObservations.AsNoTracking().Where(o => o.ScenarioExecution.TestRunId == runId).ToListAsync();
        Assert.Equal(4, observations.Count);
        Assert.All(observations, o => Assert.Equal("{\"id\":7}", o.Metadata.RootElement.GetProperty("body").GetString()));
    }

    [Fact]
    public async Task A_violated_invariant_read_back_from_the_target_makes_the_finding_fail()
    {
        var received = new ConcurrentQueue<Received>();
        using var listener = StartTarget(received, out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var duplicate = scenarios.Single(s => s.HttpMethod == "POST" && s.Path == "/orders" && s.Type == ScenarioType.DuplicateRequest).Id;
        // The target's /list always returns two records; the invariant allows one.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/projects/{projectId}/scenarios/{duplicate}", new
        {
            invariants = new object[]
            {
                new { type = "MaxRecordsAfterDuplicates", @params = new { max = 1 }, readBack = new { method = "GET", path = "/list?item={{request.body.item}}" } },
                new { type = "StatusCodeIn", @params = new { codes = new[] { 200 } } }
            }
        })).StatusCode);
        var runId = await CreateRunAsync(client, projectId, [duplicate]);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        // The read-back went out after the copies, authenticated, with the template filled from the request body
        // and without the tested endpoint's own Idempotency-Key header.
        var readBack = Assert.Single(received, r => r.Path == "/v1/list");
        Assert.Equal(("GET", "?item=book", $"Bearer {Token}", null), (readBack.Method, readBack.Query, readBack.Authorization, readBack.IdempotencyKey));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var finding = await db.ResilienceFindings.AsNoTracking().Include(f => f.ScenarioExecution).SingleAsync(f => f.TestRunId == runId);
        Assert.Equal((ResilienceFindingOutcome.Failed, RecommendationSeverity.High, ScenarioOutcome.Failed),
            (finding.Outcome, finding.Severity, finding.ScenarioExecution!.Outcome));
        Assert.Contains("2 records", finding.Summary);
        var evidence = finding.Evidence.RootElement;
        Assert.True(evidence.GetProperty("invariantViolated").GetBoolean());
        Assert.Equal(["Violated", "Held"], evidence.GetProperty("invariants").EnumerateArray().Select(i => i.GetProperty("result").GetString()));
        // Two copies and the read-back, each with its attempt number.
        Assert.Equal([1, 2, 3], evidence.GetProperty("observations").EnumerateArray().Select(o => o.GetProperty("attemptNo").GetInt32()));
        // The results page lists the finding.
        var listed = await client.GetFromJsonAsync<Backend.Features.Findings.ListFindings.Response>($"/api/projects/{projectId}/findings?run={runId}", Json);
        var row = Assert.Single(listed!.Findings);
        Assert.Equal(ResilienceFindingOutcome.Failed, row.Outcome);
        // "Rerun failed" selects the catalog scenario behind the finding.
        Assert.Equal(finding.ScenarioExecution!.ScenarioId, row.ScenarioId);
        // The failed finding was saved with the recommendation of its problem, and the page gets its title and fix.
        var advice = Recommender.For(Evaluator.Problem.DuplicateSideEffects);
        Assert.Equal(new Backend.Features.Findings.ListFindings.RecommendationInfo(advice.Title, advice.Fix), row.Recommendation);
        var recommendation = await db.Recommendations.AsNoTracking().SingleAsync(r => r.TestRunId == runId);
        Assert.Equal((finding.Id, finding.EndpointId, finding.ScenarioExecutionId, "Idempotency", RecommendationSeverity.High, "DuplicateSideEffects"),
            (recommendation.ResilienceFindingId, recommendation.EndpointId, recommendation.ScenarioExecutionId, recommendation.Category,
                recommendation.Severity, recommendation.Evidence.RootElement.GetProperty("rule").GetString()));
    }

    [Fact]
    public async Task Side_by_side_runs_endpoints_in_parallel_lanes_and_dependency_failures_alone()
    {
        using var listener = StartTarget(new ConcurrentQueue<Received>(), out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        Guid Pick(string method, string path, ScenarioType type) =>
            scenarios.Single(s => s.HttpMethod == method && s.Path == path && s.Type == type).Id;
        var orderLatency = Pick("GET", "/orders/{id}", ScenarioType.Latency);
        var orderDrop = Pick("GET", "/orders/{id}", ScenarioType.TimeoutDrop);
        var echoLatency = Pick("GET", "/echo", ScenarioType.Latency);
        var dependency = Pick("POST", "/orders", ScenarioType.DnsFailure);
        await SetParametersAsync(client, projectId, orderLatency, new { delayMs = 400 });
        await SetParametersAsync(client, projectId, echoLatency, new { delayMs = 400 });
        var runId = await CreateRunAsync(client, projectId, [orderLatency, orderDrop, echoLatency, dependency], concurrency: 3);

        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services);
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);
        Assert.All(executions.Values, e => Assert.NotNull(e.CompletedAt));
        static bool Overlap(Backend.Domain.Entities.ScenarioExecution a, Backend.Domain.Entities.ScenarioExecution b) =>
            a.StartedAt < b.CompletedAt && b.StartedAt < a.CompletedAt;

        // Two endpoints, two lanes side by side; one endpoint's scenarios one after another.
        Assert.True(Overlap(executions[echoLatency], executions[orderLatency]) || Overlap(executions[echoLatency], executions[orderDrop]));
        Assert.False(Overlap(executions[orderLatency], executions[orderDrop]));
        // The dependency failure starts only after every lane is done.
        Assert.All(executions.Values.Where(e => e.ScenarioId != dependency),
            e => Assert.True(e.CompletedAt <= executions[dependency].StartedAt));
        var run = await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        Assert.Equal(4, run.CompletedScenarios);
    }

    [Fact]
    public async Task A_runner_failure_is_retried_and_its_requests_stay_on_record()
    {
        using var listener = StartTarget(new ConcurrentQueue<Received>(), out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        var latency = scenarios.Single(s => s.HttpMethod == "GET" && s.Path == "/orders/{id}" && s.Type == ScenarioType.Latency).Id;
        await SetParametersAsync(client, projectId, latency, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [latency], runnerRetries: 1);

        // The first try's three baseline samples go through, then its faulted request hits a runner bug.
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services,
            new CrashingClients(factory.Services.GetRequiredService<IHttpMessageHandlerFactory>(), sent => sent == 4));
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
        Assert.Equal((ScenarioExecutionStatus.Completed, null), (execution.Status, execution.FailureReason));
        // The failed try's baseline is kept; the second try numbers its requests after it.
        Assert.Equal([(1, 1), (2, 1), (3, 1), (4, 2), (5, 2), (6, 2), (7, 2)], execution.Observations.OrderBy(o => o.AttemptNo)
            .Select(o => (o.AttemptNo, o.Metadata.RootElement.GetProperty("runnerAttempt").GetInt32())));
        Assert.Single(await db.ResilienceFindings.AsNoTracking().Where(f => f.TestRunId == runId).ToListAsync());
        Assert.Equal(TestRunStatus.Completed, (await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId)).Status);
    }

    [Fact]
    public async Task Runner_failures_stop_at_the_retry_limit_and_other_failures_are_not_retried()
    {
        using var listener = StartTarget(new ConcurrentQueue<Received>(), out var baseUrl);
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await SetUpAsync(client, baseUrl);
        Guid Pick(string path) => scenarios.Single(s => s.HttpMethod == "GET" && s.Path == path && s.Type == ScenarioType.Latency).Id;
        var latency = Pick("/orders/{id}");
        var noExample = Pick("/items/{sku}");
        await SetParametersAsync(client, projectId, latency, new { delayMs = 0 });
        var runId = await CreateRunAsync(client, projectId, [latency, noExample], runnerRetries: 2);

        var sends = 0;
        var executor = ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services,
            new CrashingClients(factory.Services.GetRequiredService<IHttpMessageHandlerFactory>(), sent => (sends = sent) > 0));
        Assert.True(await executor.TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);
        // One try and two retries, each stopped at its first request.
        Assert.Equal(3, sends);
        Assert.Equal((ScenarioExecutionStatus.Failed, "The runner hit an internal error during this scenario on each of 3 tries."),
            (executions[latency].Status, executions[latency].FailureReason));
        // A request the spec can't fill in fails the same way every time, so it keeps its own reason.
        Assert.Equal(ScenarioExecutionStatus.Failed, executions[noExample].Status);
        Assert.Contains("\"sku\"", executions[noExample].FailureReason);
        Assert.Equal(TestRunStatus.Failed, (await db.TestRuns.AsNoTracking().SingleAsync(r => r.Id == runId)).Status);
    }

    // Target clients whose nth request (counted from 1) throws where no HTTP failure would: a runner failure.
    private sealed class CrashingClients(IHttpMessageHandlerFactory handlers, Func<int, bool> crashes) : IHttpClientFactory
    {
        private readonly Func<int, bool> crashes = crashes;
        private int sent;

        public HttpClient CreateClient(string name) => new(new Crash(this, handlers.CreateHandler(name)));

        private sealed class Crash(CrashingClients owner, HttpMessageHandler inner) : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                owner.crashes(Interlocked.Increment(ref owner.sent))
                    ? throw new InvalidOperationException("A runner bug.")
                    : base.SendAsync(request, cancellationToken);
        }
    }

    private static async Task SetParametersAsync(HttpClient client, Guid projectId, Guid scenarioId, object parameters) =>
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PatchAsJsonAsync($"/api/projects/{projectId}/scenarios/{scenarioId}", new { parameters })).StatusCode);

    // A project with the spec imported, the loopback target and a bearer credential, and generated scenarios.
    internal static async Task<(Guid, List<GetScenarios.Row>)> SetUpAsync(
        HttpClient client, string baseUrl, int requestTimeoutSeconds = 5, string spec = Spec)
    {
        var created = await client.PostAsJsonAsync("/api/projects", new { name = "Orders" });
        var projectId = (await created.Content.ReadFromJsonAsync<ProjectResponse>())!.Id;
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = spec })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment",
            new { baseUrl, kind = "Staging", requestTimeoutSeconds, verifyTls = true, authorized = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment/credentials/bearerAuth",
            new { authType = "Bearer", secret = Token })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/projects/{projectId}/scenarios/generate", null)).StatusCode);
        var scenarios = await client.GetFromJsonAsync<GetScenarios.Response>($"/api/projects/{projectId}/scenarios", Json);
        return (projectId, scenarios!.Scenarios);
    }

    internal static async Task<Guid> CreateRunAsync(
        HttpClient client, Guid projectId, List<Guid> scenarioIds, int concurrency = 1, int runnerRetries = 0,
        bool baselineRequests = true)
    {
        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/runs",
            new { scenarioIds, concurrency, runnerRetries, baselineRequests, confirmStateChanging = true });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreateRun.Response>(Json))!.Id;
    }

    // A loopback target that records every request and echoes the path's last segment as {"id": n}. /list returns two
    // records. /stream promises
    // 100 bytes, sends 5 and closes the connection. Every response sets a session cookie.
    // With `dependency`, /orders answers with the status it returns: a target that calls a dependency of its own.
    internal static HttpListener StartTarget(ConcurrentQueue<Received> received, out string baseUrl, Func<Task<int>>? dependency = null)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        baseUrl = $"http://127.0.0.1:{port}/v1";
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var request = context.Request;
                        using var reader = new StreamReader(request.InputStream);
                        var body = await reader.ReadToEndAsync();
                        received.Enqueue(new(request.HttpMethod, request.Url!.AbsolutePath, request.Headers["Authorization"],
                            request.Headers[RunExecutor.IdempotencyHeader] ?? request.Headers["X-Idempotency-Key"], request.ContentType, body,
                            request.Headers["Cookie"], request.Url!.Query, request.Headers["X-Tenant-Id"]));
                        context.Response.Headers.Add("Set-Cookie", "session=leaked; Path=/");
                        var last = request.Url.Segments[^1];
                        if (last == "nocontent")
                        {
                            context.Response.StatusCode = 204;
                            context.Response.Close();
                            return;
                        }
                        if (last == "slow")
                            await Task.Delay(1500);
                        if (last == "stream")
                        {
                            context.Response.ContentLength64 = 100;
                            await context.Response.OutputStream.WriteAsync("{\"id\""u8.ToArray());
                            context.Response.Abort();
                            return;
                        }
                        if (last == "orders" && dependency is not null)
                            context.Response.StatusCode = await dependency();
                        var echo = last == "echo" ? request.Headers["Authorization"] : null;
                        if (echo is not null)
                            context.Response.Headers["X-Echo"] = echo;
                        var payload = Encoding.UTF8.GetBytes(last == "list" ? "{\"items\":[{},{}]}"
                            : int.TryParse(last, out var id) ? $"{{\"id\":{id}}}"
                            : echo is not null ? $"{{\"authorization\":\"{echo}\"}}" : "{}");
                        context.Response.ContentType = "application/json";
                        await context.Response.OutputStream.WriteAsync(payload);
                        context.Response.Close();
                    }
                    // A dropped request has no one left to answer.
                    catch (Exception) { }
                });
            }
        });
        return listener;
    }

    // A raw target for what HttpListener can't do: it answers the preflight probe of the base URL, and resets every
    // other connection after the response headers and 5 of the 100 promised bytes. With `unanswered`, it queues those
    // requests there and closes them cleanly without any response instead.
    private static TcpListener StartRawTarget(out string baseUrl, ConcurrentQueue<string>? unanswered = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        baseUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1";
        _ = Task.Run(async () =>
        {
            while (true)
            {
                Socket socket;
                try { socket = await listener.AcceptSocketAsync(); }
                catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using var connection = socket;
                    try
                    {
                        var buffer = new byte[4096];
                        var head = new StringBuilder();
                        while (!head.ToString().Contains("\r\n\r\n"))
                        {
                            var read = await socket.ReceiveAsync(buffer);
                            if (read == 0)
                                return;
                            head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        }
                        var probe = head.ToString().StartsWith("GET /v1 ");
                        if (!probe && unanswered is not null)
                        {
                            unanswered.Enqueue(head.ToString());
                            return;
                        }
                        await socket.SendAsync(Encoding.ASCII.GetBytes(probe
                            ? "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                            : "HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n{\"id\""));
                        if (probe)
                            return;
                        // The runner has read the headers by now. Linger 0 makes the close a reset (RST), not a clean end (FIN).
                        await Task.Delay(300);
                        socket.LingerState = new LingerOption(true, 0);
                    }
                    catch (Exception) { }
                });
            }
        });
        return listener;
    }
}
