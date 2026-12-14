using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Domain.Enums;
using Backend.Features.TestRuns;
using Backend.Infrastructure.Data;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Tests.Integration;

// The target's reset request and the order of writes (PROJECT.md 26, stateful endpoints).
[Collection(PostgreSqlCollection.Name)]
public sealed class ResetRequestTests(PostgreSqlFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private const string Spec = """
        openapi: 3.0.3
        info: {title: Fleet, version: "1.0"}
        security: [{bearerAuth: []}]
        components:
          securitySchemes:
            bearerAuth: {type: http, scheme: bearer}
        paths:
          /vehicles/{id}:
            parameters: [{name: id, in: path, required: true, schema: {type: integer, example: 7}}]
            get:
              responses: {"200": {description: ok}, "404": {description: gone}}
            delete:
              responses: {"204": {description: deleted}, "404": {description: gone}}
        """;

    private sealed record Hit(string Method, string Path, string? ResetToken, DateTimeOffset At);

    // Vehicle 7 exists until a DELETE removes it; POST /v1/test/reset brings it back and answers `resetStatus`.
    private sealed class FleetTarget : IDisposable
    {
        private readonly HttpListener listener = new();
        private volatile bool exists = true;
        private volatile bool broken;
        private int resets;
        public ConcurrentQueue<Hit> Hits { get; } = new();
        public int ResetStatus { get; set; } = 204;
        // After this many resets every request, resets included, gets a 503: a target the fault broke.
        public int? BreakAfterResets { get; init; }
        public string BaseUrl { get; }

        public FleetTarget()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            BaseUrl = $"http://127.0.0.1:{port}/v1";
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            _ = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext context;
                    try { context = await listener.GetContextAsync(); }
                    catch (Exception) { return; }
                    try
                    {
                        var request = context.Request;
                        Hits.Enqueue(new(request.HttpMethod, request.Url!.AbsolutePath, request.Headers["X-Reset-Token"], DateTimeOffset.UtcNow));
                        context.Response.StatusCode = broken ? 503 : (request.HttpMethod, request.Url.AbsolutePath) switch
                        {
                            ("POST", "/v1/test/reset") => Reset(),
                            ("GET", "/v1/vehicles/7") => exists ? 200 : 404,
                            ("DELETE", "/v1/vehicles/7") => Delete(),
                            _ => 200
                        };
                        context.Response.Close();
                    }
                    // A dropped request has no one left to answer.
                    catch (Exception) { }
                }
            });
        }

        private int Delete()
        {
            if (!exists)
                return 404;
            exists = false;
            return 204;
        }

        private int Reset()
        {
            if (ResetStatus < 300)
                exists = true;
            broken = ++resets == BreakAfterResets;
            return ResetStatus;
        }

        public List<Hit> Calls(string method, string path) =>
            Hits.Where(hit => hit.Method == method && hit.Path == $"/v1{path}").ToList();

        public void Dispose() => listener.Close();
    }

    [Fact]
    public async Task Reset_before_each_step_lets_a_delete_recover_and_writes_run_after_reads()
    {
        using var target = new FleetTarget();
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await RunExecutorTests.SetUpAsync(client, target.BaseUrl, spec: Spec);
        await SaveResetAsync(client, projectId, target.BaseUrl, "POST /test/reset");
        // A secret header scoped to the reset goes with the reset only.
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/projects/{projectId}/environment/headers",
            new { name = "X-Reset-Token", value = "reset-secret-value", secret = true, appliesTo = new[] { "POST /test/reset" } })).StatusCode);

        var read = scenarios.Single(s => s.HttpMethod == "GET" && s.Type == ScenarioType.Latency).Id;
        var delete = scenarios.Single(s => s.HttpMethod == "DELETE" && s.Type == ScenarioType.TimeoutDrop).Id;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/projects/{projectId}/scenarios/{read}",
            new { parameters = new { delayMs = 10 } })).StatusCode);
        // Concurrency 2: without the serial phase, the read and the delete would run side by side.
        var runId = await RunExecutorTests.CreateRunAsync(client, projectId, [delete, read], concurrency: 2);
        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executions = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations)
            .Where(e => e.TestRunId == runId).ToDictionaryAsync(e => e.ScenarioId);
        Assert.True(executions[read].SequenceNo < executions[delete].SequenceNo);
        Assert.Equal(ScenarioExecutionStatus.Completed, executions[delete].Status);
        // The read ran before anything was deleted.
        Assert.All(executions[read].Observations, o => Assert.Equal(200, o.UpstreamStatusCode));
        // The recovery DELETE met the vehicle again: without the reset it gets the 404 its own baseline caused, a false Failed.
        var findings = await db.ResilienceFindings.AsNoTracking()
            .Where(f => f.ScenarioExecutionId == executions[delete].Id).Select(f => f.Outcome).ToListAsync();
        Assert.DoesNotContain(ResilienceFindingOutcome.Failed, findings);
        Assert.Contains(ResilienceFindingOutcome.Passed, findings);

        // With a reset, a write sends three baseline samples like a read, each meeting the vehicle again (open decision 19).
        Assert.Equal([204, 204, 204], executions[delete].Observations.OrderBy(o => o.AttemptNo)
            .Where(o => o.Metadata.RootElement.GetProperty("phase").GetString() == "baseline").Select(o => o.UpstreamStatusCode));
        // One reset before the run, then one before each of the delete's three baseline samples, dropped request and recovery.
        var resets = target.Calls("POST", "/test/reset");
        Assert.Equal(6, resets.Count);
        Assert.All(resets, hit => Assert.Equal("reset-secret-value", hit.ResetToken));
        Assert.All(target.Calls("GET", "/vehicles/7").Concat(target.Calls("DELETE", "/vehicles/7")), hit => Assert.Null(hit.ResetToken));
        Assert.True(target.Calls("GET", "/vehicles/7").Max(hit => hit.At) <= target.Calls("DELETE", "/vehicles/7").Min(hit => hit.At));
    }

    [Fact]
    public async Task Without_a_reset_a_write_sends_one_baseline_sample()
    {
        using var target = new FleetTarget();
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await RunExecutorTests.SetUpAsync(client, target.BaseUrl, spec: Spec);

        var delete = scenarios.Single(s => s.HttpMethod == "DELETE" && s.Type == ScenarioType.TimeoutDrop).Id;
        var runId = await RunExecutorTests.CreateRunAsync(client, projectId, [delete]);
        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));

        // A second sample would meet the 404 the first one caused and make the finding Inconclusive.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
        Assert.Single(execution.Observations, o => o.Metadata.RootElement.GetProperty("phase").GetString() == "baseline");
        Assert.Empty(target.Calls("POST", "/test/reset"));
    }

    [Fact]
    public async Task A_target_the_fault_broke_still_gets_judged_and_scored_when_its_reset_fails()
    {
        // Resets before the run, the three baseline samples and the fault succeed; then the target is down, its reset included.
        using var target = new FleetTarget { BreakAfterResets = 5 };
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await RunExecutorTests.SetUpAsync(client, target.BaseUrl, spec: Spec);
        await SaveResetAsync(client, projectId, target.BaseUrl, "POST /test/reset");

        var delete = scenarios.Single(s => s.HttpMethod == "DELETE" && s.Type == ScenarioType.TimeoutDrop).Id;
        var runId = await RunExecutorTests.CreateRunAsync(client, projectId, [delete]);
        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));

        // Judged and scored like any target that did not recover, not left unscored by the failed reset.
        var run = await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json);
        Assert.Equal(TestRunStatus.Completed, run!.Status);
        Assert.NotNull(run.Score);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var execution = await db.ScenarioExecutions.AsNoTracking().Include(e => e.Observations).SingleAsync(e => e.TestRunId == runId);
        Assert.Contains(ResilienceFindingOutcome.Failed, await db.ResilienceFindings.AsNoTracking()
            .Where(f => f.ScenarioExecutionId == execution.Id).Select(f => f.Outcome).ToListAsync());
        var recovery = execution.Observations.OrderBy(o => o.AttemptNo).Last();
        Assert.Equal(("recovery", 503), (recovery.Metadata.RootElement.GetProperty("phase").GetString(), recovery.UpstreamStatusCode));
        Assert.Equal("The reset request POST /test/reset answered 503.", recovery.Metadata.RootElement.GetProperty("resetFailed").GetString());
        Assert.Equal(6, target.Calls("POST", "/test/reset").Count);
    }

    [Fact]
    public async Task A_failing_reset_stops_the_run_before_anything_else_is_sent()
    {
        using var target = new FleetTarget { ResetStatus = 500 };
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (projectId, scenarios) = await RunExecutorTests.SetUpAsync(client, target.BaseUrl, spec: Spec);

        // The reset must be a method and a path that stays on the target.
        foreach (var invalid in new[] { "reset", "POST http://elsewhere.test/reset", "FETCH /reset" })
        {
            var refused = await client.PutAsJsonAsync($"/api/projects/{projectId}/environment", new
            {
                baseUrl = target.BaseUrl, kind = "Staging", requestTimeoutSeconds = 5, verifyTls = true, authorized = true,
                resetRequest = invalid
            });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("resetRequest", await refused.Content.ReadAsStringAsync());
        }
        await SaveResetAsync(client, projectId, target.BaseUrl, "POST /test/reset");

        var read = scenarios.First(s => s.HttpMethod == "GET").Id;
        var runId = await RunExecutorTests.CreateRunAsync(client, projectId, [read]);
        Assert.True(await ActivatorUtilities.CreateInstance<RunExecutor>(factory.Services).TickAsync(CancellationToken.None));

        var run = await client.GetFromJsonAsync<GetRun.Response>($"/api/projects/{projectId}/runs/{runId}", Json);
        Assert.Equal(TestRunStatus.Failed, run!.Status);
        Assert.Equal("The reset request POST /test/reset answered 500. Nothing else was sent.", run.FailureMessage);
        Assert.Empty(target.Calls("GET", "/vehicles/7"));
    }

    private static async Task SaveResetAsync(HttpClient client, Guid projectId, string baseUrl, string resetRequest)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/projects/{projectId}/environment", new
        {
            baseUrl, kind = "Staging", requestTimeoutSeconds = 5, verifyTls = true, authorized = true, resetRequest
        })).StatusCode);
        var saved = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{projectId}/environment");
        Assert.Equal(resetRequest, saved.GetProperty("target").GetProperty("resetRequest").GetString());
    }
}
