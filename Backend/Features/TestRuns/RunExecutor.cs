using System.Net;
using System.Text;
using System.Text.Json;
using Backend.Domain.Entities;
using Backend.Domain.Enums;
using Backend.Features.ApiSpecs;
using Backend.Features.Environments;
using Backend.Features.Scenarios;
using Backend.Infrastructure.Data;
using Backend.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.TestRuns;

// Background runner (FeaturesFlow 2.16, 2.17). Takes Queued runs oldest first and works through each run's scenario
// executions, up to the run's concurrency at once, each endpoint's in order, then the writes one at a time
// (ExecuteRunAsync); with a reset request, the target is reset before the run and before each step of a write. A scenario the runner
// itself failed is tried again up to the run's runner retries. Each scenario sends optional baseline requests (three for
// a read, and for a write three with a reset request or one without), then the fault. Latency, Timeout / Drop and Duplicate Request are direct requests; 5xx Storm, 429 Throttle, Malformed JSON, Empty Response, Slow Drip and Auth Expiry go
// through the FaultInjector (PROJECT.md 10). Dependency failure, and those four injector faults when their path is the
// dependency's, arm the DependencySimulator in the target's outbound path instead.
// Every request is stored as an HttpObservation, and each completed scenario is evaluated into its findings
// (2.18, Evaluator). A run whose every scenario ran is then scored (2.19, Scorer).
// shortcut: one run at a time for every project, so a long run holds up the other projects' queues; run them side by side when that hurts.
public sealed class RunExecutor(
    IServiceScopeFactory scopes, IHttpClientFactory httpClientFactory, CredentialProtector protector, TimeProvider time,
    DependencySimulator simulator, ILogger<RunExecutor> logger) : BackgroundService
{
    public const string IdempotencyHeader = "Idempotency-Key";
    // Vendor-prefixed names such as X-Idempotency-Key are idempotency keys too.
    public static bool IsIdempotencyHeader(string name) => name.EndsWith(IdempotencyHeader, StringComparison.OrdinalIgnoreCase);
    public const string NoDependency = "No dependency URL is set for this target, so the simulator has nothing to stand in for. Add one in Settings.";
    public const string SimulatorNotInPath = "The target made no call through the dependency simulator during the faulted request, so the fault never reached it.";
    public const string ForbiddenNeedsAccount = "A forbidden credential needs the credential of an account without access to this operation. Add one to the scheme's credential in Settings.";
    public const string NoCredential = "No credential is stored for this operation, so there is none to take away.";
    private const int MaxStoredBodyBytes = 16 * 1024;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(1);
    // How long an opened circuit breaker gets to close again, asked every BreakerPoll (PROJECT.md 12.3, decision 10).
    public static readonly TimeSpan BreakerWait = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan BreakerPoll = TimeSpan.FromSeconds(5);
    private const int BaselineSamples = 3;

    private sealed record RunConfig(int Concurrency, bool BaselineRequests, int RunnerRetries, TargetConfig Target);

    private sealed record TargetConfig(string BaseUrl, bool VerifyTls, int RequestTimeoutSeconds, string? ResetRequest = null);

    private sealed record Context(Guid RunId, RunConfig Config, ApiEnvironment Environment, List<SchemeInfo> Schemes, JsonElement Document);

    // RunnerAttempt counts the runner's tries at this scenario, from 1; each observation records it.
    private sealed record Execution(
        Guid Id, Guid EndpointId, ScenarioType ScenarioType, JsonDocument Parameters, JsonDocument Invariants, string HttpMethod,
        string Path,
        JsonDocument EndpointParameters, JsonDocument? RequestBody, JsonDocument? Security, JsonDocument? TestValues, int RunnerAttempt);

    // The endpoint's request, ready to be sent any number of times. Authenticate applies the stored credentials, or with
    // an Authentication Expiry `sent` value ("missing", "invalid", "expired", "forbidden") what that sends in their place.
    // JsonBody is Body before a form was encoded, for the read-back templates.
    // EnvironmentHeaders is the part of Headers that is not the endpoint's own. HasExpired and HasForbidden: at least one
    // of the credentials has that extra stored.
    private sealed record Prepared(
        HttpMethod Method, Uri Url, byte[]? Body, byte[]? JsonBody, string? ContentType, List<KeyValuePair<string, string>> Headers,
        List<KeyValuePair<string, string>> EnvironmentHeaders, List<string> Secrets, Action<HttpRequestMessage, string?> Authenticate,
        bool HasCredential, bool HasExpired, bool HasForbidden)
    {
        // The first idempotency key header the request carries, from the spec or the environment, or the standard name.
        public string KeyHeader => Headers.Select(header => header.Key).FirstOrDefault(IsIdempotencyHeader) ?? IdempotencyHeader;

        // Puts the key, or none, in every idempotency key header, so a second name (an environment header beside the
        // spec's own) can't carry a fresh key on each copy that is meant to share one.
        public void SetKey(HttpRequestMessage request, Guid? key)
        {
            foreach (var name in Headers.Select(header => header.Key).Where(IsIdempotencyHeader)
                .Distinct(StringComparer.OrdinalIgnoreCase).DefaultIfEmpty(IdempotencyHeader))
            {
                request.Headers.Remove(name);
                if (key is { } value)
                    request.Headers.TryAddWithoutValidation(name, value.ToString());
            }
        }

        public HttpRequestMessage Create(HttpContent? content = null)
        {
            // An empty body where there is none: without content the HTTP handler quietly re-sends the request, up to
            // three more times, when the target closes without answering, and those extra requests would go unrecorded.
            var request = new HttpRequestMessage(Method, Url) { Content = content ?? new ByteArrayContent(Body ?? []) };
            if (Body is not null)
                // The spec's own media type, so application/vnd.api+json is not sent as application/json.
                request.Content!.Headers.TryAddWithoutValidation("Content-Type", ContentType);
            foreach (var (name, configured) in Headers)
            {
                // A fresh key per request: with the spec's fixed example, a correct target replays its stored answer
                // and the request never really runs. The duplicate scenario replaces it with its own key afterwards.
                var value = IsIdempotencyHeader(name) ? Guid.NewGuid().ToString() : configured;
                // Content headers (a global Content-Type) only fit on the body; a request without one has nothing to describe.
                if (!request.Headers.TryAddWithoutValidation(name, value) && (content is not null || Body is not null))
                {
                    request.Content!.Headers.Remove(name);
                    request.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }
            Authenticate(request, null);
            return request;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recovered = false;
        var failing = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!recovered)
                    await RecoverAsync(stoppingToken);
                recovered = true;
                var taken = await TickAsync(stoppingToken);
                failing = false;
                if (taken)
                    continue;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // For example the database is not up yet; the next tick tries again. An outage is an error once, not every poll.
                logger.Log(failing ? LogLevel.Debug : LogLevel.Error, exception, "The run executor could not poll for runs.");
                failing = true;
                // No run executes between ticks, so a run a failed tick left Running is orphaned: recovery fails it.
                recovered = false;
            }
            await Task.Delay(PollInterval, time, stoppingToken);
        }
    }

    // Executes the oldest Queued run, if there is one, then marks the executions of finished runs that never started
    // as Skipped (2.17). Returns whether a run was taken. Public so tests can drive the runner without the polling loop.
    public async Task<bool> TickAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var taken = await RunNextAsync(db, cancellationToken);
        var now = time.GetUtcNow();
        await db.ScenarioExecutions
            .Where(execution => execution.Status == ScenarioExecutionStatus.Queued
                && execution.TestRun.Status != TestRunStatus.Queued && execution.TestRun.Status != TestRunStatus.Running)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(execution => execution.Status, ScenarioExecutionStatus.Skipped)
                .SetProperty(execution => execution.FailureReason, "The run ended before this scenario started.")
                .SetProperty(execution => execution.CompletedAt, now), cancellationToken);
        return taken;
    }

    // Runs a previous process or a failed tick left Running have no runner any more, so they fail.
    // shortcut: assumes one backend instance; with several, a restarting one would fail runs another is executing. Claim runs with a lease then.
    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = time.GetUtcNow();
        await db.ScenarioExecutions.Where(execution => execution.Status == ScenarioExecutionStatus.Running)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(execution => execution.Status, ScenarioExecutionStatus.Failed)
                .SetProperty(execution => execution.FailureReason, "The runner stopped during this scenario.")
                .SetProperty(execution => execution.CompletedAt, now), cancellationToken);
        await db.TestRuns.Where(run => run.Status == TestRunStatus.Running)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(run => run.Status, TestRunStatus.Failed)
                .SetProperty(run => run.FailureMessage, "The runner stopped before this run finished.")
                .SetProperty(run => run.CompletedAt, now), cancellationToken);
    }

    private async Task<bool> RunNextAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var next = await db.TestRuns.Where(run => run.Status == TestRunStatus.Queued).OrderBy(run => run.CreatedAt)
            .Select(run => (Guid?)run.Id).FirstOrDefaultAsync(cancellationToken);
        if (next is not { } runId)
            return false;
        // Conditional, so a run cancelled since the query above is never started.
        var startedAt = time.GetUtcNow();
        if (await db.TestRuns.Where(run => run.Id == runId && run.Status == TestRunStatus.Queued)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(run => run.Status, TestRunStatus.Running)
                    .SetProperty(run => run.StartedAt, startedAt), cancellationToken) == 0)
            return true;

        string? failure;
        try
        {
            failure = await ExecuteRunAsync(db, runId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Run {RunId} stopped on a runner error.", runId);
            db.ChangeTracker.Clear();
            failure = "The runner hit an internal error and stopped this run.";
            var now = time.GetUtcNow();
            await db.ScenarioExecutions
                .Where(execution => execution.TestRunId == runId && execution.Status == ScenarioExecutionStatus.Running)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(execution => execution.Status, ScenarioExecutionStatus.Failed)
                    .SetProperty(execution => execution.FailureReason, "The runner hit an internal error during this scenario.")
                    .SetProperty(execution => execution.CompletedAt, now), cancellationToken);
        }

        // Completed when every scenario ran, PartiallyCompleted when some did, Failed when none did.
        var statuses = await db.ScenarioExecutions.Where(execution => execution.TestRunId == runId)
            .Select(execution => execution.Status).ToListAsync(cancellationToken);
        var completed = statuses.Count(status => status == ScenarioExecutionStatus.Completed);
        var result = failure is null && completed == statuses.Count ? TestRunStatus.Completed
            : completed > 0 ? TestRunStatus.PartiallyCompleted : TestRunStatus.Failed;
        failure ??= result == TestRunStatus.Failed ? "No scenario could be executed. Each scenario shows why." : null;
        var completedAt = time.GetUtcNow();

        // Only a run whose every scenario ran is scored (FeaturesFlow 2.19): the dashboards read any run that has a score.
        Scorer.Result? score = null;
        List<EndpointResult> endpointResults = [];
        if (result == TestRunStatus.Completed)
        {
            var findings = (await db.ResilienceFindings.Where(finding => finding.TestRunId == runId)
                    .Select(finding => new
                    {
                        finding.EndpointId, finding.Pattern, finding.Category, finding.Outcome,
                        Type = (ScenarioType?)finding.ScenarioExecution!.ScenarioType
                    })
                    .ToListAsync(cancellationToken))
                .Select(finding => (finding.EndpointId,
                    Scored: (finding.Category ?? Scorer.CategoryOf(finding.Type, finding.Pattern), finding.Outcome)))
                .ToList();
            score = Scorer.Score(findings.Select(finding => finding.Scored).ToList());
            // The same method per endpoint; an endpoint with no scored findings gets no row.
            endpointResults = findings.GroupBy(finding => finding.EndpointId)
                .Select(group => (EndpointId: group.Key, Score: Scorer.Score(group.Select(finding => finding.Scored).ToList())))
                .Where(endpoint => endpoint.Score.Overall is not null)
                .Select(endpoint => new EndpointResult
                {
                    TestRunId = runId, EndpointId = endpoint.EndpointId, OverallScore = endpoint.Score.Overall!.Value,
                    Evidence = JsonSerializer.SerializeToDocument(endpoint.Score.Categories, JsonSerializerOptions.Web),
                    CreatedAt = completedAt
                })
                .ToList();
        }
        var overall = score?.Overall;
        var coverage = score?.Coverage;
        var categoryScores = score is null ? null : JsonSerializer.SerializeToDocument(score.Categories, JsonSerializerOptions.Web);

        // One transaction: a run never has a score without its endpoint scores.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Conditional, so a cancelled run stays Cancelled and unscored.
        var finished = await db.TestRuns.Where(run => run.Id == runId && run.Status == TestRunStatus.Running)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(run => run.Status, result)
                .SetProperty(run => run.FailureMessage, failure)
                .SetProperty(run => run.ResilienceScore, overall)
                .SetProperty(run => run.EvidenceCoverage, coverage)
                .SetProperty(run => run.CategoryScores, categoryScores)
                .SetProperty(run => run.CompletedAt, completedAt), cancellationToken);
        if (finished == 1 && endpointResults.Count > 0)
        {
            db.EndpointResults.AddRange(endpointResults);
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    // Returns why the run could not start at all, or null once it went through its scenarios.
    private async Task<string?> ExecuteRunAsync(ApplicationDbContext db, Guid runId, CancellationToken cancellationToken)
    {
        var run = await db.TestRuns.AsNoTracking().Where(run => run.Id == runId)
            .Select(run => new { run.ApiSpecId, run.EnvironmentId, run.RunConfig, run.ApiSpec.ParsedDocument })
            .SingleAsync(cancellationToken);
        // The target comes from the run's configuration snapshot, so editing the environment later can't redirect it.
        var config = run.RunConfig.Deserialize<RunConfig>(JsonSerializerOptions.Web)!;
        var environment = await db.ApiEnvironments.AsNoTracking()
            .Include(environment => environment.Headers).Include(environment => environment.AuthProfiles)
            .SingleAsync(environment => environment.Id == run.EnvironmentId, cancellationToken);
        // Headers and credentials are read live. After a move to another host they belong to that host, not to this snapshot's.
        if (!TargetClient.SameOrigin(environment.BaseUrl, new Uri(config.Target.BaseUrl)))
            return "The environment moved to another host after this run was created, so nothing was sent. Start a new run.";
        // The run's own spec, not the active one: a re-import while the run is queued must not change its auth schemes.
        var document = run.ParsedDocument.RootElement;
        var context = new Context(runId, config, environment, await SchemeInfo.ForSpecAsync(db, run.ApiSpecId, document, cancellationToken),
            document);
        var executions = await db.ScenarioExecutions.AsNoTracking()
            .Where(execution => execution.TestRunId == runId).OrderBy(execution => execution.SequenceNo)
            .Select(execution => new Execution(
                execution.Id, execution.EndpointId, execution.ScenarioType, execution.Parameters, execution.Invariants,
                execution.Endpoint.HttpMethod,
                execution.Endpoint.Path, execution.Endpoint.Parameters, execution.Endpoint.RequestBodySchema,
                execution.Endpoint.SecurityRequirements, execution.TestValues, 1))
            .ToListAsync(cancellationToken);
        // Every scenario starts from the target's test data as the reset leaves it, not as the last run did.
        if (await ResetAsync(context, cancellationToken) is { } resetFailed)
            return $"{resetFailed} Nothing else was sent.";

        var concurrency = Math.Clamp(config.Concurrency, 1, CreateRun.MaxConcurrency);
        // Side by side, scenarios in the dependency path wait and then run alone: the armed simulator applies its fault to
        // every call through the environment's route, so a scenario running beside one would meet a fault it never asked for.
        bool Alone(Execution execution) =>
            concurrency > 1 && DependencySimulator.Applies(execution.ScenarioType, execution.Parameters.RootElement);
        // One lane per endpoint, its scenarios in sequence order, since two scenarios on one endpoint at once would count
        // each other's records. With concurrency 1, a single lane keeps the sequence order whatever it is sorted by.
        // Writes come last (CreateRun's order) and one at a time: each resets the target, which would pull the data out
        // from under a scenario beside it, and without a reset two writes would still change each other's data.
        bool Serial(Execution execution) => Alone(execution) || CreateRun.IsStateChanging(execution.HttpMethod);
        var lanes = executions.Where(execution => !Serial(execution))
            .GroupBy(execution => concurrency == 1 ? Guid.Empty : execution.EndpointId).ToList();
        await Parallel.ForEachAsync(lanes, new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken },
            async (lane, token) =>
            {
                foreach (var execution in lane)
                    if (!await RunScenarioAsync(context, execution, token))
                        return;
            });
        foreach (var execution in executions.Where(Serial))
            if (!await RunScenarioAsync(context, execution, cancellationToken))
                break;
        return null;
    }

    // Sends the target's reset request with the environment headers that apply to it. Returns why it failed, or null
    // when it answered 2xx or none is set.
    private async Task<string?> ResetAsync(Context context, CancellationToken cancellationToken)
    {
        var target = context.Config.Target;
        if (target.ResetRequest is not { } reset)
            return null;
        var space = reset.IndexOf(' ');
        if (TargetClient.Combine(target.BaseUrl, reset[(space + 1)..]) is not { } url)
            return $"The reset request {reset} does not stay on the target host, so it was not sent.";
        var (headers, headerError) = TargetClient.GlobalHeaders(context.Environment.Headers, reset, protector);
        if (headerError is not null)
            return headerError;
        // An empty body, like Prepared.Create, so the HTTP handler never re-sends it unseen.
        var request = new HttpRequestMessage(new HttpMethod(reset[..space]), url) { Content = new ByteArrayContent([]) };
        foreach (var (name, value, _) in headers)
            if (!request.Headers.TryAddWithoutValidation(name, value))
                request.Content.Headers.TryAddWithoutValidation(name, value);
        using (request)
        {
            var probe = await TargetClient.SendAsync(httpClientFactory, request, target.VerifyTls, target.RequestTimeoutSeconds,
                cancellationToken);
            return probe.Status is >= 200 and < 300 ? null
                : probe.Status is { } status ? $"The reset request {reset} answered {status}."
                : $"The reset request {reset} failed: {probe.Error}";
        }
    }

    // Runs one scenario and stores its status. A runner failure is tried again up to the run's runner retries
    // (PROJECT.md 10.3); every other result already says what happened. Returns false when the run was cancelled first.
    private async Task<bool> RunScenarioAsync(Context context, Execution execution, CancellationToken cancellationToken)
    {
        // Its own scope: scenarios run side by side, and a DbContext serves one caller at a time.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Re-checked before every scenario (2.17): a cancelled run starts nothing new; TickAsync skips the rest.
        var startedAt = time.GetUtcNow();
        if (await db.ScenarioExecutions
                .Where(row => row.Id == execution.Id && row.Status == ScenarioExecutionStatus.Queued
                    && row.TestRun.Status == TestRunStatus.Running)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.Status, ScenarioExecutionStatus.Running)
                    .SetProperty(row => row.StartedAt, startedAt), cancellationToken) == 0)
            return false;

        ScenarioExecutionStatus status;
        string? reason;
        for (var runnerAttempt = 1; ; runnerAttempt++)
        {
            try
            {
                (status, reason) = await ExecuteScenarioAsync(db, context, execution with { RunnerAttempt = runnerAttempt },
                    cancellationToken);
                break;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A runner failure in one scenario is never the target's, and the run goes on. A cancelled run is not retried.
                logger.LogError(exception, "Scenario execution {ExecutionId} stopped on a runner error (try {Try}).", execution.Id,
                    runnerAttempt);
                db.ChangeTracker.Clear();
                if (runnerAttempt > context.Config.RunnerRetries
                    || !await db.TestRuns.AnyAsync(run => run.Id == context.RunId && run.Status == TestRunStatus.Running,
                        cancellationToken))
                {
                    (status, reason) = (ScenarioExecutionStatus.Failed, runnerAttempt == 1
                        ? "The runner hit an internal error during this scenario."
                        : $"The runner hit an internal error during this scenario on each of {runnerAttempt} tries.");
                    break;
                }
                await Task.Delay(RetryPause, time, cancellationToken);
            }
        }
        db.ChangeTracker.Clear();

        var completedAt = time.GetUtcNow();
        await db.ScenarioExecutions.Where(row => row.Id == execution.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Status, status)
                .SetProperty(row => row.FailureReason, reason)
                .SetProperty(row => row.CompletedAt, completedAt), cancellationToken);
        // Counts every scenario the runner finished, skipped and runner errors included, so progress reaches the total.
        await db.TestRuns.Where(row => row.Id == context.RunId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.CompletedScenarios, row => row.CompletedScenarios + 1), cancellationToken);
        return true;
    }

    private async Task<(ScenarioExecutionStatus, string?)> ExecuteScenarioAsync(
        ApplicationDbContext db, Context context, Execution execution, CancellationToken cancellationToken)
    {
        var parameters = execution.Parameters.RootElement;
        var simulated = DependencySimulator.Applies(execution.ScenarioType, parameters);
        // The gaps that need no credential are checked before Prepare too: no fix to the spec makes the scenario runnable,
        // so its reason must not be a spec problem.
        if (SkipReason(execution.ScenarioType, parameters, context.Environment, hasCredential: true, hasForbidden: true) is { } gap)
            return (ScenarioExecutionStatus.Skipped, gap);
        var (prepared, error) = Prepare(context, execution);
        if (prepared is null)
            return (ScenarioExecutionStatus.Failed, error);
        if (SkipReason(execution.ScenarioType, parameters, context.Environment, prepared.HasCredential, prepared.HasForbidden) is { } skip)
            return (ScenarioExecutionStatus.Skipped, skip);
        // A retry numbers its requests after the ones a failed try already stored, so no two share a number.
        var attempt = execution.RunnerAttempt == 1 ? 0
            : await db.HttpObservations.Where(observation => observation.ScenarioExecutionId == execution.Id)
                .MaxAsync(observation => (int?)observation.AttemptNo, cancellationToken) ?? 0;
        var observations = new List<HttpObservation>();
        // Saved one by one, so the live view shows each request as it finishes.
        async Task<HttpObservation> RecordAsync(Task<HttpObservation> sending)
        {
            var observation = await sending;
            observations.Add(observation);
            db.HttpObservations.Add(observation);
            await db.SaveChangesAsync(cancellationToken);
            return observation;
        }

        // A write resets the target before each step (baseline, fault, recovery), so a DELETE's recovery meets the record
        // again instead of a 404 its own baseline caused (PROJECT.md 26). The copies of a duplicate, the retries of a storm
        // and a dependency failure's burst are one step on purpose, and read-backs must see what the fault left, so none
        // resets in between. A burst is judged on its dependency calls, and a reset mid-outage could reach the breaker.
        var resets = context.Config.Target.ResetRequest is not null && CreateRun.IsStateChanging(execution.HttpMethod);
        async Task<string?> ResetStepAsync() => resets ? await ResetAsync(context, cancellationToken) : null;
        // After the fault, a failed reset may be the fault's own doing: the recovery request goes out anyway, carrying the
        // failure, so the evaluator still judges whether the target recovered instead of the scenario going unscored.
        async Task<Dictionary<string, object?>> RecoveryAsync()
        {
            var metadata = new Dictionary<string, object?> { ["phase"] = "recovery" };
            if (await ResetStepAsync() is { } failed)
                metadata["resetFailed"] = failed;
            return metadata;
        }

        HttpObservation? baseline = null;
        // Duplicate requests are the scenario's own requests; a baseline would add one more record for the invariant to count.
        if (execution.ScenarioType == ScenarioType.Baseline
            || (context.Config.BaselineRequests && execution.ScenarioType != ScenarioType.DuplicateRequest))
        {
            // Several samples, so one fast answer can't set the bar (PROJECT.md 26, open decision 19). A write sends
            // them only when the target has a reset request, which runs before each one: every sample then meets the
            // same state and leaves no extra record. Without one a write sends one sample, as a second would meet the
            // record the first created or deleted.
            var samples = new List<HttpObservation>();
            for (var count = CreateRun.IsStateChanging(execution.HttpMethod) && !resets ? 1 : BaselineSamples; samples.Count < count;)
            {
                if (await ResetStepAsync() is { } resetFailed)
                    return (ScenarioExecutionStatus.Failed, resetFailed);
                var sample = await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    new() { ["phase"] = "baseline" }, cancellationToken));
                // An unreachable target means the experiment never ran (PROJECT.md 10.3): skipped, not the target's failure.
                if (sample.OutcomeType == ObservationOutcomeType.ConnectionError)
                    return (ScenarioExecutionStatus.Skipped, $"The target was unreachable: {sample.ErrorType}");
                samples.Add(sample);
            }
            baseline = Evaluator.Baseline(samples);
            if (execution.ScenarioType == ScenarioType.Baseline)
                return (ScenarioExecutionStatus.Completed, null);
        }

        if (await ResetStepAsync() is { } faultReset)
            return (ScenarioExecutionStatus.Failed, faultReset);
        HttpObservation[] faults = [];
        switch (execution.ScenarioType)
        {
            case var _ when simulated:
                // The fault is in the target's outbound path (PROJECT.md 10.2): the runner's own request is sent as
                // usual, and the simulator applies the fault to the calls the target makes to its dependency meanwhile.
                // Dependency failure may send several requests while the dependency is down, to see whether the target
                // stops calling it: a circuit breaker (PROJECT.md 12.3, decision 10). Stored before `requests` existed: one.
                var requests = execution.ScenarioType == ScenarioType.DnsFailure
                    && parameters.TryGetProperty("requests", out var burst) ? burst.GetInt32() : 1;
                var opened = false;
                using (var armed = simulator.Arm(context.Environment.Id, execution.ScenarioType, parameters))
                {
                    var burstFaults = new List<HttpObservation>();
                    for (var index = 0; index < requests; index++)
                    {
                        // The live call log ({total, calls}): it is written into the observation when the request ends.
                        var log = armed.Next();
                        var metadata = new Dictionary<string, object?> { ["phase"] = "fault", ["dependencyCalls"] = log };
                        if (execution.ScenarioType == ScenarioType.DnsFailure)
                            metadata["dependency"] = parameters.GetProperty("dependency").GetString();
                        var fault = await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                            metadata, cancellationToken));
                        burstFaults.Add(fault);
                        // The stored count, not the live log: a call arriving after the request ended must not make the
                        // runner and the evaluator disagree on whether the breaker opened.
                        var calls = Evaluator.CallLog(fault).Total;
                        // A target that answered without calling its dependency never met the fault (PROJECT.md 10.3).
                        if (index == 0 && fault.OutcomeType != ObservationOutcomeType.ConnectionError && calls == 0)
                            return (ScenarioExecutionStatus.Skipped, SimulatorNotInPath);
                        // Answered without calling after earlier requests did: the breaker opened.
                        opened |= index > 0 && fault.UpstreamStatusCode is not null && calls == 0;
                    }
                    faults = [.. burstFaults];
                }
                // A target that honours Retry-After leaves its dependency alone until it has passed: wait it out, as in
                // the runner's path, so the recovery shows the target once its dependency may be called again, and the
                // next scenario's fault isn't missed by a target still waiting (it would be Skipped as not in the path).
                if (execution.ScenarioType == ScenarioType.Throttle429)
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(parameters.GetProperty("retryAfterSeconds").GetInt32(),
                        context.Config.Target.RequestTimeoutSeconds)), time, cancellationToken);
                var recovery = await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    await RecoveryAsync(), cancellationToken));
                // An open breaker turns the next request away too, until it closes: ask again until the target answers
                // normally, so a breaker is not taken for a target that never recovered, and the next scenario does not
                // meet it still open. The evaluator judges the last of these requests. A baseline that did not succeed gets
                // no breaker finding (Evaluator.Dependency), so there is nothing to wait for. Without a baseline a 4xx may be
                // the endpoint's normal answer (Evaluator.Compare), so only a 5xx or no answer means the breaker is open.
                var giveUp = time.GetUtcNow() + BreakerWait;
                opened &= baseline is null || (baseline.UpstreamStatusCode < 400 && baseline.ErrorType is null);
                var normal = baseline is null ? 500 : 400;
                while (opened && !(recovery.UpstreamStatusCode < normal && recovery.ErrorType is null)
                    && time.GetUtcNow() + BreakerPoll <= giveUp)
                {
                    await Task.Delay(BreakerPoll, time, cancellationToken);
                    recovery = await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                        await RecoveryAsync(), cancellationToken));
                }
                break;
            case ScenarioType.Latency:
                // Runner-side delay (PROJECT.md 10.2): the request reaches the target late.
                var delayMs = parameters.GetProperty("delayMs").GetInt32();
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), time, cancellationToken);
                faults = [await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    new() { ["phase"] = "fault", ["delayMs"] = delayMs }, cancellationToken))];
                break;
            case ScenarioType.TimeoutDrop:
                var mode = parameters.GetProperty("mode").GetString();
                faults = [await RecordAsync(SendAsync(context, execution, prepared,
                    prepared.Create(new StalledContent(prepared.Body ?? [], hold: mode == "hold")), ++attempt, null,
                    new() { ["phase"] = "fault", ["mode"] = mode }, cancellationToken))];
                // The runner ended that request itself, so it shows nothing about the target. A normal request
                // afterwards is the evidence: did the target get over the abandoned one?
                await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    await RecoveryAsync(), cancellationToken));
                break;
            case ScenarioType.DuplicateRequest:
                var copies = parameters.GetProperty("copies").GetInt32();
                var key = parameters.GetProperty("key").GetString();
                var gapMs = parameters.GetProperty("delayMs").GetInt32();
                var shared = Guid.NewGuid();
                var first = attempt;
                // Staggered starts: with no gap the copies race each other, like a double submit.
                faults = await Task.WhenAll(Enumerable.Range(1, copies).Select(async copy =>
                {
                    await Task.Delay(TimeSpan.FromMilliseconds((copy - 1) * gapMs), time, cancellationToken);
                    var request = prepared.Create();
                    Guid? idempotencyKey = key switch { "same" => shared, "different" => Guid.NewGuid(), _ => null };
                    prepared.SetKey(request, idempotencyKey);
                    return await SendAsync(context, execution, prepared, request, first + copy, idempotencyKey,
                        new() { ["phase"] = "fault", ["copy"] = copy, ["key"] = key }, cancellationToken);
                }));
                attempt += copies;
                observations.AddRange(faults);
                db.HttpObservations.AddRange(faults);
                await db.SaveChangesAsync(cancellationToken);
                break;
            case ScenarioType.ServerErrorStorm:
                var count = parameters.GetProperty("count").GetInt32();
                var probability = parameters.GetProperty("probability").GetDouble();
                // One logical operation retried: every attempt, the one that gets through included, carries the same key.
                var retryKey = Guid.NewGuid();
                var keyed = prepared.Headers.Any(header => IsIdempotencyHeader(header.Key));
                HttpRequestMessage Retry()
                {
                    var request = prepared.Create();
                    if (keyed)
                        prepared.SetKey(request, retryKey);
                    return request;
                }
                // shortcut: the retries follow each other at once, like a client without backoff; add a gap setting
                // when backoff evidence is wanted.
                // Below probability 1 some "fault" rows are plain Forwarded answers; a Storm rule must not assume all were injected.
                var storm = new List<HttpObservation>();
                for (var index = 0; index < count; index++)
                    storm.Add(await RecordAsync(SendAsync(context, execution, prepared, Retry(), ++attempt, keyed ? retryKey : null,
                        new() { ["phase"] = "fault" }, cancellationToken, inject: Random.Shared.NextDouble() < probability)));
                faults = [.. storm];
                await RecordAsync(SendAsync(context, execution, prepared, Retry(), ++attempt, keyed ? retryKey : null,
                    new() { ["phase"] = "recovery" }, cancellationToken));
                break;
            case ScenarioType.Throttle429:
                var retryAfter = parameters.GetProperty("retryAfterSeconds").GetInt32();
                faults = [await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    new() { ["phase"] = "fault" }, cancellationToken, inject: true))];
                // What a client that respects Retry-After does next. No 429 reached the runner when the target itself
                // failed, so there is nothing to wait for.
                // shortcut: waits no longer than the request timeout (Retry-After may be an hour); raise the cap when
                // long waits are part of the evidence.
                if (faults[0].OutcomeType == ObservationOutcomeType.ModifiedResponse)
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(retryAfter, context.Config.Target.RequestTimeoutSeconds)),
                        time, cancellationToken);
                await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    await RecoveryAsync(), cancellationToken));
                break;
            case ScenarioType.MalformedJson or ScenarioType.EmptyResponse:
                // The target is not affected by what happens to its answer afterwards, so there is nothing to recover from.
                faults = [await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    new() { ["phase"] = "fault" }, cancellationToken, inject: true))];
                break;
            case ScenarioType.SlowDrip:
                faults = [await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    new() { ["phase"] = "fault" }, cancellationToken, inject: true))];
                await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    await RecoveryAsync(), cancellationToken));
                break;
            case ScenarioType.AuthExpiry:
                // A request-side fault: the target itself has to reject it, so its answer is recorded as it came.
                // An expired credential can't be made from outside, so without a stored one an invalid one stands in.
                var credential = parameters.GetProperty("credential").GetString();
                var sent = credential switch
                {
                    "missing" or "forbidden" => credential,
                    "expired" when prepared.HasExpired => "expired",
                    _ => "invalid"
                };
                var altered = prepared with { Authenticate = (request, _) => prepared.Authenticate(request, sent) };
                faults = [await RecordAsync(SendAsync(context, execution, altered, altered.Create(), ++attempt, null,
                    new() { ["phase"] = "fault", ["credential"] = credential, ["sent"] = sent }, cancellationToken))];
                await RecordAsync(SendAsync(context, execution, prepared, prepared.Create(), ++attempt, null,
                    await RecoveryAsync(), cancellationToken));
                break;
        }
        // The baseline's rule, for scenarios without one: no request reached the target, so the experiment never ran.
        if (faults.Length > 0 && faults.All(fault => fault.OutcomeType == ObservationOutcomeType.ConnectionError))
            return (ScenarioExecutionStatus.Skipped, $"The target was unreachable: {faults[0].ErrorType}");

        // Read-back requests of the invariants (2.14): a GET after the fault that shows the state it left behind.
        // shortcut: sent right after the last response, so a target that writes asynchronously may not show the record
        // yet; add a wait setting to the read-back when that happens.
        // The GET carries the environment's headers and the credentials, not the tested endpoint's own header parameters.
        var invariants = execution.Invariants.Deserialize<List<Invariant>>(ScenarioRules.Json) ?? [];
        for (var index = 0; index < invariants.Count; index++)
        {
            // A path that can't be filled in or leaves the target host is not sent; the evaluator reports the invariant as not evaluated.
            if (invariants[index].ReadBack?.Path is not { } template
                || Evaluator.ResolveReadBack(template, prepared.JsonBody) is not { } path
                || TargetClient.Combine(context.Config.Target.BaseUrl, path) is not { } url)
                continue;
            var readBack = prepared with { Method = HttpMethod.Get, Url = url, Body = null, Headers = prepared.EnvironmentHeaders };
            await RecordAsync(SendAsync(context, execution with { HttpMethod = "GET", Path = path }, readBack, readBack.Create(),
                ++attempt, null, new() { ["phase"] = "readBack", ["invariant"] = index }, cancellationToken));
        }

        var findings = Evaluator.Evaluate(execution.ScenarioType, parameters, invariants, observations);
        if (findings.Count > 0)
        {
            // One transaction: a finding never exists without its scenario's outcome, or without its recommendation.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var finding in findings)
            {
                var saved = new ResilienceFinding
                {
                    TestRunId = context.RunId, EndpointId = execution.EndpointId, ScenarioExecutionId = execution.Id,
                    Pattern = finding.Pattern, Category = finding.Category, Outcome = finding.Outcome, Severity = finding.Severity,
                    Summary = finding.Summary, Evidence = finding.Evidence, CreatedAt = time.GetUtcNow()
                };
                db.ResilienceFindings.Add(saved);
                // A Failed or Degraded finding gets the fix its problem calls for (FeaturesFlow 2.22).
                if (finding.Problem is { } problem)
                {
                    var advice = Recommender.For(problem);
                    db.Recommendations.Add(new Recommendation
                    {
                        TestRunId = context.RunId, EndpointId = execution.EndpointId, ScenarioExecutionId = execution.Id,
                        ResilienceFinding = saved, Category = finding.Category.ToString(), Severity = finding.Severity,
                        Title = advice.Title, Description = advice.Why, Remediation = advice.Fix,
                        Evidence = JsonSerializer.SerializeToDocument(new { rule = problem.ToString() }, JsonSerializerOptions.Web),
                        CreatedAt = time.GetUtcNow()
                    });
                }
            }
            await db.SaveChangesAsync(cancellationToken);
            // The scenario's outcome is its worst finding; one that was judged outranks one that could not be.
            var outcome = findings.Select(finding => finding.Outcome switch
            {
                ResilienceFindingOutcome.Failed => ScenarioOutcome.Failed,
                ResilienceFindingOutcome.Degraded => ScenarioOutcome.Degraded,
                ResilienceFindingOutcome.Passed => ScenarioOutcome.Passed,
                ResilienceFindingOutcome.Inconclusive => ScenarioOutcome.Inconclusive,
                _ => ScenarioOutcome.NotApplicable
            }).MinBy(outcome => outcome switch
            {
                ScenarioOutcome.Failed => 0, ScenarioOutcome.Degraded => 1, ScenarioOutcome.Passed => 2,
                ScenarioOutcome.Inconclusive => 3, _ => 4
            });
            await db.ScenarioExecutions.Where(row => row.Id == execution.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Outcome, outcome), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return (ScenarioExecutionStatus.Completed, null);
    }

    // The operation's own security requirements, or the spec's global ones.
    public static JsonElement Requirements(JsonDocument? operation, JsonElement root) =>
        operation?.RootElement ?? (root.TryGetProperty("security", out var global) ? global : default);

    // OpenAPI security lists alternatives, and each alternative needs all of its schemes together. The first one whose
    // schemes all have a stored credential is sent in full; without one the request goes unauthenticated.
    public static List<(SchemeInfo Scheme, AuthProfile Profile)> ChooseCredentials(
        JsonElement requirements, List<SchemeInfo> schemes, ICollection<AuthProfile> profiles)
    {
        (SchemeInfo, AuthProfile)? Credential(string name) =>
            schemes.FirstOrDefault(scheme => scheme.Name == name) is { } scheme
            && profiles.FirstOrDefault(profile => profile.Name == name
                && profile.AuthType != AuthType.None && profile.SecretCipherText is not null) is { } profile
                ? (scheme, profile) : null;
        var chosen = requirements.ValueKind == JsonValueKind.Array
            ? requirements.EnumerateArray().Where(requirement => requirement.ValueKind == JsonValueKind.Object)
                .Select(requirement => requirement.EnumerateObject().Select(scheme => scheme.Name).ToList())
                .FirstOrDefault(names => names.Count > 0 && names.All(name => Credential(name) is not null))
            : null;
        return (chosen ?? []).Select(name => Credential(name)!.Value).ToList();
    }

    // Why a scenario is skipped for a gap in the settings, or null. ExecuteScenarioAsync applies it, and GetPreflight uses
    // it to warn before a run that a skip leaves the run unscored. hasCredential and hasForbidden: of the chosen credentials.
    public static string? SkipReason(
        ScenarioType type, JsonElement parameters, ApiEnvironment environment, bool hasCredential, bool hasForbidden)
    {
        if (DependencySimulator.Applies(type, parameters) && environment.DependencyUrl is null)
            return NoDependency;
        if (type != ScenarioType.AuthExpiry)
            return null;
        var forbidden = parameters.GetProperty("credential").GetString() == "forbidden";
        if (forbidden && environment.AuthProfiles.All(profile => profile.ForbiddenCipherText is null))
            return ForbiddenNeedsAccount;
        // Without a stored credential the faulted request would be the baseline again.
        if (!hasCredential)
            return NoCredential;
        return forbidden && !hasForbidden ? ForbiddenNeedsAccount : null;
    }

    // Builds the endpoint's request from its saved test values or the spec's examples (TestValues), the environment's global headers and the stored credential.
    // An error means the request can't be built: a runner failure, never the target's.
    private (Prepared?, string?) Prepare(Context context, Execution execution)
    {
        var root = context.Document;
        var operation = $"{execution.HttpMethod} {execution.Path}";
        var path = execution.Path;
        var query = new List<string>();
        var headers = new List<KeyValuePair<string, string>>();
        // The run's snapshot of the saved values, so later edits don't change what this run sends.
        var filled = TestValues.Fill(root, execution.EndpointParameters.RootElement, execution.RequestBody?.RootElement,
            execution.TestValues?.RootElement);
        if (filled.Missing.Count > 0)
            return (null, TestValues.RunnerMessage(filled.Missing[0]));
        var (environmentHeaders, headerError) = TargetClient.GlobalHeaders(context.Environment.Headers, operation, protector);
        if (headerError is not null)
            return (null, headerError);
        var fromEnvironment = environmentHeaders.Select(header => new KeyValuePair<string, string>(header.Name, header.Value)).ToList();
        var chosen = ChooseCredentials(Requirements(execution.Security, root), context.Schemes, context.Environment.AuthProfiles);
        // An API key the spec also lists as a parameter goes out as the credential only. The parameter's own value would
        // stay on the requests that Authentication Expiry sends without a valid key.
        bool IsCredential(TestValues.Input input) => chosen.Any(credential => credential.Profile.AuthType == AuthType.ApiKey
            && credential.Scheme.In == input.In && string.Equals(credential.Scheme.ParameterName, input.Name,
                input.In == "header" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        foreach (var (input, value) in filled.Parameters)
        {
            if (IsCredential(input))
                continue;
            if (input.In == "path")
                path = path.Replace($"{{{input.Name}}}", Uri.EscapeDataString(value));
            else if (input.In == "query")
                query.Add($"{Uri.EscapeDataString(input.Name)}={Uri.EscapeDataString(value)}");
            // The global header wins over the spec's header of the same name, as a credential wins over both; sending both
            // would merge them into one value ("demo, t-01"), and a value that is never sent can't fail the scenario.
            else if (fromEnvironment.Any(global => global.Key.Equals(input.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            // The HTTP client refuses non-ASCII values and line breaks, and that refusal would look like the target's
            // failure. Tabs, which HTTP allows, are refused too, as AddHeader refuses them in global headers.
            else if (value.Any(c => c is < ' ' or > '~'))
                return (null, $"The {input.Name} header value must be printable ASCII. Change it in the endpoint's test values.");
            else
                headers.Add(new(input.Name, value));
        }
        var jsonBody = filled.Body is { } sent ? Encoding.UTF8.GetBytes(sent.GetRawText()) : null;
        var (body, contentType) = (jsonBody, filled.ContentType);
        var form = filled.Body is not null && FormBody.IsForm(filled.ContentType!);
        if (form)
            (body, contentType) = FormBody.Encode(filled.ContentType!, filled.Body!.Value, root, filled.BodyInput!.Schema);

        // A path key can hold a query or a fragment of its own ("/pets?kind=a", "/pets#list"), though OpenAPI doesn't allow
        // it. Ours joins that query, and goes before the fragment, which is never sent.
        var bare = path.Split('#')[0];
        var suffix = query.Count > 0 ? $"{bare}{(bare.Contains('?') ? '&' : '?')}{string.Join('&', query)}" : path;
        if (TargetClient.Combine(context.Config.Target.BaseUrl, suffix) is not { } url)
            return (null, $"{operation} does not stay on the target host, so it was not called.");

        headers.AddRange(fromEnvironment);
        // A global Content-Type, often application/json, would misname an encoded form or drop its boundary.
        if (form)
            headers.RemoveAll(header => header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
        var secrets = environmentHeaders.Where(header => header.Secret).Select(header => header.Value).ToList();

        var credentials = new List<(SchemeInfo Scheme, AuthType Type, string Secret, string? Username, string? Expired, string? Forbidden, string? ForbiddenUsername)>();
        // The extras are only decrypted for the scenario that sends them, so a broken one can't fail the others.
        var extras = execution.ScenarioType == ScenarioType.AuthExpiry;
        foreach (var (scheme, profile) in chosen)
        {
            if (protector.TryUnprotect(profile.SecretCipherText!, profile.Id) is not { } secret)
                return (null, $"The credential of {scheme.Name} could not be decrypted. Enter the secret again.");
            string? expired = null, forbidden = null;
            if (extras && profile.ExpiredCipherText is not null && (expired = protector.TryUnprotect(profile.ExpiredCipherText, profile.Id)) is null)
                return (null, $"The expired credential of {scheme.Name} could not be decrypted. Enter it again.");
            if (extras && profile.ForbiddenCipherText is not null && (forbidden = protector.TryUnprotect(profile.ForbiddenCipherText, profile.Id)) is null)
                return (null, $"The forbidden credential of {scheme.Name} could not be decrypted. Enter it again.");
            var config = CredentialConfig.From(profile.PublicConfig);
            credentials.Add((scheme, profile.AuthType, secret, config.Username, expired, forbidden, config.ForbiddenUsername));
            secrets.AddRange(new[] { secret, expired, forbidden }.OfType<string>());
        }
        // A scheme without the extra keeps its own credential: of an API key and a user token sent together, usually
        // only the user token differs for an expired session or an account without access.
        void Authenticate(HttpRequestMessage request, string? sent)
        {
            if (sent == "missing")
                return;
            foreach (var credential in credentials)
            {
                var (secret, username) = sent switch
                {
                    "invalid" => (FaultInjector.InvalidCredential, credential.Username),
                    "expired" when credential.Expired is not null => (credential.Expired, credential.Username),
                    "forbidden" when credential.Forbidden is not null => (credential.Forbidden, credential.ForbiddenUsername),
                    _ => (credential.Secret, credential.Username)
                };
                TargetClient.Authenticate(request, credential.Type, secret, username, credential.Scheme);
            }
        }

        return (new Prepared(new HttpMethod(execution.HttpMethod), url, body, jsonBody, contentType, headers, fromEnvironment, secrets, Authenticate,
            credentials.Count > 0, credentials.Any(c => c.Expired is not null), credentials.Any(c => c.Forbidden is not null)), null);
    }

    // Sends one request with the environment's timeout and records what came back. With inject, the scenario's fault is
    // applied to the target's answer on its way to the runner (FaultInjector).
    private async Task<HttpObservation> SendAsync(
        Context context, Execution execution, Prepared prepared, HttpRequestMessage request, int attemptNo, Guid? correlationId,
        Dictionary<string, object?> metadata, CancellationToken cancellationToken, bool inject = false)
    {
        var target = context.Config.Target;
        var parameters = execution.Parameters.RootElement;
        var drip = inject && execution.ScenarioType == ScenarioType.SlowDrip;
        using var sent = request;
        using var client = TargetClient.CreateClient(httpClientFactory, target.VerifyTls);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(target.RequestTimeoutSeconds));
        // The key as sent, so the evidence shows it on every keyed request, not only on those a scenario keys itself.
        correlationId ??= request.Headers.TryGetValues(prepared.KeyHeader, out var sentKeys)
            && Guid.TryParse(sentKeys.FirstOrDefault(), out var sentKey) ? sentKey : null;
        // The spec path, not the sent URL: it matches the endpoint, and an apiKey in the query never gets stored.
        var observation = new HttpObservation
        {
            ScenarioExecutionId = execution.Id, AttemptNo = attemptNo, CorrelationId = correlationId,
            RequestMethod = execution.HttpMethod, RequestPath = execution.Path, RequestStartedAt = time.GetUtcNow(),
            RequestBytes = request.Content?.Headers.ContentLength
        };
        // A target that echoes its request must not get the credential stored: the secrets as sent, as a URL shows them,
        // and the Authorization value (Basic sends base64, not the secret itself).
        // shortcut: exact matches only; a secret the target re-encodes another way gets through. Parse the body when that matters.
        // shortcut: secrets under 8 characters are not redacted, since replacing "1234" or "test" would rewrite ordinary
        // numbers and words in the body; require longer secrets when a short one must never be stored.
        var secrets = prepared.Secrets.Append(request.Headers.Authorization?.Parameter)
            .Where(secret => secret is { Length: >= 8 }).SelectMany(secret => new[] { secret!, Uri.EscapeDataString(secret!) })
            .Distinct().ToList();
        string Redact(string text) => secrets.Aggregate(text, (kept, secret) => kept.Replace(secret, "[redacted]"));
        // Requests of a failed try stay on record; this tells them apart from the try that counted.
        metadata["runnerAttempt"] = execution.RunnerAttempt;
        var started = time.GetTimestamp();
        using var kept = new MemoryStream();
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            // The target's status is also the client's, unless a fault is injected below.
            observation.UpstreamStatusCode = observation.ClientStatusCode = (int)response.StatusCode;
            observation.OutcomeType = ObservationOutcomeType.Forwarded;
            // Kept for evaluation (invariants on fields and headers). Cookies may carry the target's sessions, so they aren't.
            metadata["headers"] = response.Headers.Concat(response.Content.Headers)
                .Where(header => !header.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(header => header.Key, header => Redact(string.Join(", ", header.Value)));
            // Slow Drip: the injector takes the body a few bytes at a time, so the target faces a slow reader.
            // shortcut: a body that fits the socket buffers has left the target before the first pause; only larger
            // ones hold its connection open.
            await ReadBodyAsync(response, kept, observation, drip ? parameters.GetProperty("bytes").GetInt32() : 8192,
                drip ? TimeSpan.FromMilliseconds(parameters.GetProperty("intervalMs").GetInt32()) : TimeSpan.Zero, timeout.Token);
        }
        catch (IOException) when (!cancellationToken.IsCancellationRequested)
        {
            // Thrown only while reading the body (a clean close as HttpIOException, a reset as a plain IOException), so the
            // status came back: a response the target cut short, not a runner error.
            observation.ErrorType = "The target closed the connection before the response body ended.";
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException)
        {
            // Only StalledContent cancels a request on its own: that is a drop. Only a connection that was never made is
            // unreachable: a target that accepts it and then closes, resets or answers garbage failed during the experiment.
            observation.OutcomeType = timeout.IsCancellationRequested ? ObservationOutcomeType.Timeout
                : exception is OperationCanceledException ? ObservationOutcomeType.Dropped
                : exception is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError
                    or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError }
                    ? ObservationOutcomeType.ConnectionError
                : ObservationOutcomeType.Forwarded;
            observation.ErrorType = observation.OutcomeType switch
            {
                ObservationOutcomeType.Dropped => "The runner closed the connection before the response.",
                ObservationOutcomeType.Forwarded => "The target accepted the connection but closed it without a valid response.",
                // The target did answer; the injector's own pace is what ran out the clock.
                ObservationOutcomeType.Timeout when drip && observation.UpstreamStatusCode is not null =>
                    $"The slow read did not finish within {target.RequestTimeoutSeconds} s.",
                _ => TargetClient.Describe(exception is OperationCanceledException ? new TaskCanceledException() : exception,
                    target.RequestTimeoutSeconds)
            };
        }
        // Whatever part of the body arrived, also when the target cut it off or the timeout hit mid-body.
        string? body = null;
        if (observation.ResponseBytes is not null)
            // PostgreSQL jsonb rejects \u0000, which binary bodies contain.
            metadata["body"] = body = Redact(Encoding.UTF8.GetString(kept.GetBuffer(), 0, (int)kept.Length).Replace('\0', '�'));
        // Only an answer the target completed can be replaced. The upstream columns and "body" stay the target's own;
        // the client status and "clientBody" are what the runner was made to see. The fault works on the redacted
        // body, so cutting it can't leave half a secret behind.
        // shortcut: only the stored first 16 KB of a body are corrupted; corrupt the stream when larger bodies matter.
        if (inject && observation is { ErrorType: null, UpstreamStatusCode: { } status } && body is not null
            && FaultInjector.Apply(execution.ScenarioType, parameters, status, body) is { } injected)
        {
            observation.ClientStatusCode = injected.Status;
            observation.OutcomeType = ObservationOutcomeType.ModifiedResponse;
            if (injected.Body is not null)
                metadata["clientBody"] = injected.Body;
            if (injected.RetryAfterSeconds is { } seconds)
                metadata["clientHeaders"] = new Dictionary<string, string> { ["Retry-After"] = seconds.ToString() };
        }
        observation.DurationMs = (long)time.GetElapsedTime(started).TotalMilliseconds;
        observation.RequestCompletedAt = time.GetUtcNow();
        observation.Metadata = JsonSerializer.SerializeToDocument(metadata, JsonSerializerOptions.Web);
        return observation;
    }

    // Keeps the first 16 KB of the body in kept and counts every byte in ResponseBytes as it arrives, so a read that
    // fails part way still leaves what came before it. Reads at most `chunk` bytes at a time, with `pause` in between.
    private async Task ReadBodyAsync(
        HttpResponseMessage response, MemoryStream kept, HttpObservation observation, int chunk, TimeSpan pause,
        CancellationToken cancellationToken)
    {
        observation.ResponseBytes = 0;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[chunk];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            kept.Write(buffer, 0, (int)Math.Min(read, MaxStoredBodyBytes - kept.Length));
            observation.ResponseBytes += read;
            if (pause > TimeSpan.Zero)
                await Task.Delay(pause, time, cancellationToken);
        }
    }

    // The request body for Timeout / Drop. hold: send the headers and never finish the body, so the target has to time
    // the request out. drop: send the whole request, then close the connection before the response.
    // shortcut: while holding, HTTP/1.1 can't read an early response (a 408), so a hold always records a timeout. Move
    // holds to the injector when that evidence is needed.
    private sealed class StalledContent(byte[] body, bool hold) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (hold)
            {
                await stream.FlushAsync(cancellationToken);
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            await stream.WriteAsync(body, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            throw new OperationCanceledException("The runner dropped the connection.");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        // A hold is chunked, so even a request without a body stays open.
        protected override bool TryComputeLength(out long length)
        {
            length = body.Length;
            return !hold;
        }
    }
}
