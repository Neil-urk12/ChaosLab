using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Domain.Entities;
using Backend.Domain.Enums;
using Backend.Features.Findings;
using Backend.Features.Projects;
using Backend.Features.TestRuns;
using Backend.Infrastructure.Data;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Tests.Integration;

[Collection(PostgreSqlCollection.Name)]
public sealed class ProjectDashboardTests(PostgreSqlFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Project_detail_reports_latest_scored_run_and_hides_non_member_projects()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);

        var detail = await client.GetFromJsonAsync<GetProject.Response>($"/api/projects/{seeded.ProjectId}", Json);

        Assert.NotNull(detail);
        Assert.Equal(new GetProject.EnvironmentInfo("Prod-like test", "https://api.example.test"), detail.DefaultEnvironment);
        Assert.Equal(3, detail.EndpointCount);
        Assert.Equal(2, detail.ScenarioCount);
        Assert.Equal(2, detail.CompletedRunCount);
        Assert.Equal(2, detail.FailedFindingCount);
        Assert.Equal(seeded.LatestRunId, detail.Latest!.RunId);
        Assert.Equal(78m, detail.Latest.Score);
        Assert.Equal(70m, detail.Latest.PreviousScore);
        decimal? Category(ScoringCategory category) => detail.Latest.Breakdown!.Single(score => score.Category == category).Score;
        Assert.Equal(75m, Category(ScoringCategory.Retry));
        Assert.Equal(100m, Category(ScoringCategory.Timeout));
        Assert.Null(Category(ScoringCategory.GracefulDegradation));
        Assert.Equal("3.0.3", detail.Spec!.OpenApiVersion);
        Assert.Equal(ProjectRole.Owner, Assert.Single(detail.Members).Role);
        Assert.All(detail.Findings, finding => Assert.Equal(seeded.LatestRunId, seeded.FindingRuns[finding.Id]));
        Assert.Equal(2, detail.Findings.Count);
        Assert.Equal(["Running", "Completed", "Completed"], detail.RecentRuns.Select(run => run.Status.ToString()));
        Assert.Equal(2, detail.RecentRuns[1].FailedFindings);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/projects/{seeded.OtherProjectId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/projects/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Overview_aggregates_only_member_projects()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);

        var overview = await client.GetFromJsonAsync<GetOverview.Response>("/api/projects/overview", Json);

        Assert.NotNull(overview);
        Assert.Equal(1, overview.ProjectCount);
        Assert.Equal(3, overview.EndpointCount);
        Assert.Equal(3, overview.RunsLast7Days);
        Assert.Equal(74m, overview.AverageScore);
        Assert.Equal(2, overview.ScoredRunsLast30Days);
        Assert.Equal(2, overview.FailedFindingCount);
        Assert.Equal([70m, 78m], overview.ScoreTrend.Select(point => point.Score));
        Assert.All(overview.Findings, finding => Assert.Equal(seeded.ProjectId, finding.ProjectId));
        Assert.All(overview.RecentRuns, run => Assert.Equal(seeded.ProjectId, run.ProjectId));
        var project = Assert.Single(overview.RecentProjects);
        Assert.Equal((78m, 2, "https://api.example.test"), (project.LatestScore, project.FailedFindings, project.BaseUrl));
    }

    // The overview page rounds both averages to whole points and subtracts them, so both must arrive equally rounded:
    // 70.4967 would show as 70, but as 71 once rounded to 70.50.
    [Fact]
    public async Task Overview_rounds_the_previous_average_like_the_current_one()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var latest = await db.TestRuns.SingleAsync(run => run.Id == seeded.LatestRunId);
            db.AddRange(new[] { 70.49m, 70.50m, 70.50m }.Select(score => Run(latest.ProjectId, latest.ApiSpecId,
                latest.EnvironmentId, latest.RequestedById, DateTimeOffset.UtcNow.AddDays(-45), score)));
            await db.SaveChangesAsync();
        }

        var overview = await client.GetFromJsonAsync<GetOverview.Response>("/api/projects/overview", Json);

        Assert.Equal(74m, overview!.AverageScore);
        Assert.Equal(70.50m, overview.PreviousAverageScore);
    }

    [Fact]
    public async Task List_reports_inventory_columns_for_member_projects()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);

        var row = Assert.Single((await client.GetFromJsonAsync<List<ListProjects.Row>>("/api/projects", Json))!);

        Assert.Equal(seeded.ProjectId, row.Id);
        Assert.Equal(("Prod-like test", "https://api.example.test"), (row.EnvironmentName, row.BaseUrl));
        Assert.Equal(2, row.ScenarioCount);
        Assert.Equal(78m, row.LatestScore);
        Assert.NotNull(row.LastRunAt);
    }

    [Fact]
    public async Task Run_history_numbers_runs_and_reports_score_change_and_coverage()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Both seeded scenarios share one endpoint; one more on another endpoint makes two endpoints tested.
            var scenarios = await db.ChaosScenarios.Where(row => row.Endpoint.ApiSpec.ProjectId == seeded.ProjectId).ToListAsync();
            var otherEndpointId = await db.ResilienceFindings
                .Where(row => row.TestRunId == seeded.LatestRunId && row.EndpointId != scenarios[0].EndpointId)
                .Select(row => row.EndpointId).FirstAsync();
            var other = new ChaosScenario
            {
                Id = Guid.NewGuid(), EndpointId = otherEndpointId, ScenarioType = ScenarioType.Latency, Parameters = JsonDocument.Parse("{}")
            };
            db.Add(other);
            db.AddRange(scenarios.Append(other).Select((scenario, index) => new ScenarioExecution
            {
                Id = Guid.NewGuid(), TestRunId = seeded.LatestRunId, EndpointId = scenario.EndpointId, ScenarioId = scenario.Id,
                SequenceNo = index + 1, ScenarioType = scenario.ScenarioType, Parameters = JsonDocument.Parse("{}")
            }));
            await db.SaveChangesAsync();
        }

        var url = $"/api/projects/{seeded.ProjectId}/runs";
        async Task<ListRuns.Response> Get(string query = "") =>
            (await client.GetFromJsonAsync<ListRuns.Response>(url + query, Json))!;

        var all = await Get();
        var runs = all.Runs;
        Assert.Equal((3, 3, 1), (all.Total, all.Matched, all.Page));
        Assert.Equal(["Prod-like test"], all.Environments);
        Assert.Equal(["1.0"], all.ScoringVersions);
        Assert.Equal([3, 2, 1], runs.Select(run => run.Number));
        Assert.Equal(TestRunStatus.Running, runs[0].Status);
        Assert.Null(runs[0].EvidenceCoverage);
        Assert.Equal((seeded.LatestRunId, 78m, 70m), (runs[1].Id, runs[1].Score, runs[1].PreviousScore));
        // The stored coverage, rounded: not counted from the findings, which are all scored here.
        Assert.Equal(67, runs[1].EvidenceCoverage);
        Assert.Equal([0, 2, 0], runs.Select(run => run.EndpointsTested));
        Assert.Null(runs[2].PreviousScore);
        // Scored before coverage was stored.
        Assert.Null(runs[2].EvidenceCoverage);

        var second = await Get("?pageSize=2&page=2");
        Assert.Equal((3, 2), (second.Matched, second.Page));
        Assert.Equal([1], second.Runs.Select(run => run.Number));
        Assert.Equal(2, (await Get("?pageSize=2&page=9")).Page);
        Assert.Equal([2], (await Get("?query=RUN-002")).Runs.Select(run => run.Number));
        Assert.Equal(3, (await Get("?query=admin")).Matched);
        Assert.Equal(0, (await Get("?query=nobody")).Matched);
        Assert.Equal([3], (await Get("?status=Running")).Runs.Select(run => run.Number));
        Assert.Equal(0, (await Get("?environment=Staging")).Matched);
        Assert.Equal([3, 2], (await Get("?days=2")).Runs.Select(run => run.Number));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "?pageSize=500")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "?status=Bogus")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/projects/{seeded.OtherProjectId}/runs")).StatusCode);
    }

    [Fact]
    public async Task Run_history_score_change_compares_only_completed_runs_on_same_environment_and_scoring_version()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var latest = await db.TestRuns.SingleAsync(run => run.Id == seeded.LatestRunId);
            var staging = new ApiEnvironment
            {
                Id = Guid.NewGuid(), ProjectId = seeded.ProjectId, Name = "Staging", BaseUrl = "https://staging.example.test",
                CreatedById = latest.RequestedById
            };
            // Each scored between the 70 run (-2d) and the 78 run (-1d), and each must be skipped.
            var now = DateTimeOffset.UtcNow;
            var otherEnvironment = Run(seeded.ProjectId, latest.ApiSpecId, staging.Id, latest.RequestedById, now.AddHours(-36), 40);
            var otherVersion = Run(seeded.ProjectId, latest.ApiSpecId, latest.EnvironmentId, latest.RequestedById, now.AddHours(-32), 50);
            otherVersion.ScoringVersion = "2.0";
            var partial = Run(seeded.ProjectId, latest.ApiSpecId, latest.EnvironmentId, latest.RequestedById, now.AddHours(-28), 60);
            partial.Status = TestRunStatus.PartiallyCompleted;
            db.AddRange(staging, otherEnvironment, otherVersion, partial);
            await db.SaveChangesAsync();
        }

        var all = await client.GetFromJsonAsync<ListRuns.Response>($"/api/projects/{seeded.ProjectId}/runs", Json);
        Assert.Equal(70m, all!.Runs.Single(run => run.Id == seeded.LatestRunId).PreviousScore);
    }

    [Fact]
    public async Task Run_detail_reports_number_previous_run_and_failing_timelines()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        var failed = seeded.FindingRuns.First(pair => pair.Value == seeded.LatestRunId).Key;
        var skippedId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var finding = await db.ResilienceFindings.SingleAsync(row => row.Id == failed);
            var scenario = await db.ChaosScenarios.FirstAsync(row => row.EndpointId == finding.EndpointId);
            var execution = new ScenarioExecution
            {
                Id = Guid.NewGuid(), TestRunId = finding.TestRunId, EndpointId = finding.EndpointId, ScenarioId = scenario.Id,
                SequenceNo = 1, ScenarioType = ScenarioType.DuplicateRequest, Parameters = JsonDocument.Parse("{}")
            };
            var start = DateTimeOffset.UtcNow.AddDays(-1);
            db.Add(execution);
            // Inserted out of order: the timeline sorts by request start.
            // The second has no phase, like a row recorded before phases were stored.
            foreach (var (attempt, at, metadata) in new[]
                     {
                         (2, start.AddSeconds(3), "{}"),
                         (1, start, """{"phase":"fault","headers":{"Content-Type":"application/json"},"body":"{\"id\":7}"}""")
                     })
                db.Add(new HttpObservation
                {
                    Id = Guid.NewGuid(), ScenarioExecutionId = execution.Id, AttemptNo = attempt, RequestMethod = "POST",
                    RequestPath = "/payments", RequestStartedAt = at, ClientStatusCode = 201, Metadata = JsonDocument.Parse(metadata)
                });
            // A skipped execution with only a passing finding: counted as skipped, no timeline.
            db.Add(new ScenarioExecution
            {
                Id = skippedId, TestRunId = finding.TestRunId, EndpointId = finding.EndpointId, ScenarioId = scenario.Id,
                SequenceNo = 2, ScenarioType = ScenarioType.Latency, Parameters = JsonDocument.Parse("{}"),
                Status = ScenarioExecutionStatus.Skipped
            });
            finding.ScenarioExecutionId = execution.Id;
            await db.SaveChangesAsync();
        }

        var url = $"/api/projects/{seeded.ProjectId}/runs";
        var run = (await client.GetFromJsonAsync<GetRun.Response>($"{url}/{seeded.LatestRunId}", Json))!;

        Assert.Equal((2, 78m, 1), (run.Number, run.Score, run.SkippedScenarios));
        Assert.Equal((1, 70m), (run.Previous!.Number, run.Previous.Score));
        var timeline = Assert.Single(run.Timelines);
        Assert.Equal((ScenarioType.DuplicateRequest, "/payments"), (timeline.ScenarioType, timeline.Path));
        Assert.Equal([1, 2], timeline.Events.Select(e => e.AttemptNo));
        Assert.Equal(["fault", null], timeline.Events.Select(e => e.Phase));

        // One request's stored evidence, served only through its own run.
        var observationUrl = $"{url}/{seeded.LatestRunId}/observations/{timeline.Events[0].Id}";
        var observation = (await client.GetFromJsonAsync<GetObservation.Response>(observationUrl, Json))!;
        Assert.Equal(timeline.Events[0].Id, observation.Id);
        Assert.Equal("""{"id":7}""", observation.Metadata.GetProperty("body").GetString());
        Assert.Equal("application/json", observation.Metadata.GetProperty("headers").GetProperty("Content-Type").GetString());
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"{url}/{run.Previous!.Id}/observations/{timeline.Events[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/projects/{seeded.OtherProjectId}/runs/{seeded.LatestRunId}/observations/{timeline.Events[0].Id}")).StatusCode);

        // A requested execution without a failing finding has no failure timeline; one already listed is not repeated.
        var linked = (await client.GetFromJsonAsync<GetRun.Response>($"{url}/{seeded.LatestRunId}?timeline={skippedId}", Json))!;
        Assert.Equal([timeline.ExecutionId], linked.Timelines.Select(t => t.ExecutionId));
        var again = (await client.GetFromJsonAsync<GetRun.Response>($"{url}/{seeded.LatestRunId}?timeline={timeline.ExecutionId}", Json))!;
        Assert.Single(again.Timelines);

        // A finished run lists every scenario in run order, and each one opens on its own, failing or not.
        Assert.Null(run.Live);
        Assert.Equal([timeline.ExecutionId, skippedId], run.Scenarios!.Select(s => s.ExecutionId));
        Assert.Equal(ScenarioExecutionStatus.Skipped, run.Scenarios![1].Status);
        var scenarioUrl = $"{url}/{seeded.LatestRunId}/scenarios";
        var skipped = (await client.GetFromJsonAsync<GetScenario.Response>($"{scenarioUrl}/{skippedId}", Json))!;
        Assert.Equal((2, ScenarioExecutionStatus.Skipped, ScenarioType.Latency), (skipped.RunNumber, skipped.Status, skipped.Timeline.ScenarioType));
        Assert.Empty(skipped.Timeline.Events);
        var failing = (await client.GetFromJsonAsync<GetScenario.Response>($"{scenarioUrl}/{timeline.ExecutionId}", Json))!;
        Assert.Equal(timeline.Events.Select(e => e.Id), failing.Timeline.Events.Select(e => e.Id));
        Assert.Equal(JsonValueKind.Object, failing.Parameters.ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{url}/{run.Previous!.Id}/scenarios/{skippedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/projects/{seeded.OtherProjectId}/runs/{seeded.LatestRunId}/scenarios/{skippedId}")).StatusCode);

        // The stored scores, endpoints worst first.
        Assert.Equal(66.67m, run.EvidenceCoverage);
        Assert.Equal(8, run.Categories!.Count);
        Assert.Equal(75m, run.Categories.Single(c => c.Category == ScoringCategory.Retry).Score);
        Assert.Equal([40m, 90m], run.Endpoints.Select(e => e.Score));

        var first = (await client.GetFromJsonAsync<GetRun.Response>($"{url}/{run.Previous.Id}", Json))!;
        // A run with no stored breakdown gets none: nothing is worked out from its findings.
        Assert.Equal((null, null), (first.EvidenceCoverage, first.Categories));
        Assert.Empty(first.Endpoints);
        Assert.Null(first.Previous);
        Assert.Empty(first.Timelines);
        var foreign = (await client.GetFromJsonAsync<GetRun.Response>($"{url}/{run.Previous.Id}?timeline={timeline.ExecutionId}", Json))!;
        Assert.Empty(foreign.Timelines);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{url}/{Guid.NewGuid()}")).StatusCode);
        // Another project's run is not served through this project.
        var otherRun = seeded.FindingRuns.Values.Except([seeded.LatestRunId, run.Previous.Id]).Single();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{url}/{otherRun}")).StatusCode);
    }

    [Fact]
    public async Task Run_detail_serves_a_requested_failing_timeline_beyond_the_worst()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        var ids = new List<Guid>();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var endpointId = (await db.ResilienceFindings.FirstAsync(row => row.TestRunId == seeded.LatestRunId)).EndpointId;
            var scenario = await db.ChaosScenarios.FirstAsync(row => row.EndpointId == endpointId);
            // Equal severity, so run order decides and the last one falls outside the worst MaxTimelines.
            for (var sequence = 1; sequence <= GetRun.MaxTimelines + 1; sequence++)
            {
                var execution = new ScenarioExecution
                {
                    Id = Guid.NewGuid(), TestRunId = seeded.LatestRunId, EndpointId = endpointId, ScenarioId = scenario.Id,
                    SequenceNo = sequence, ScenarioType = ScenarioType.Latency, Parameters = JsonDocument.Parse("{}")
                };
                db.AddRange(execution, new ResilienceFinding
                {
                    Id = Guid.NewGuid(), TestRunId = seeded.LatestRunId, EndpointId = endpointId, ScenarioExecutionId = execution.Id,
                    Outcome = ResilienceFindingOutcome.Failed, Summary = "Failed", Evidence = JsonDocument.Parse("{}")
                });
                ids.Add(execution.Id);
            }
            await db.SaveChangesAsync();
        }

        var url = $"/api/projects/{seeded.ProjectId}/runs/{seeded.LatestRunId}";
        var run = (await client.GetFromJsonAsync<GetRun.Response>(url, Json))!;
        Assert.Equal(ids[..^1], run.Timelines.Select(t => t.ExecutionId));

        var linked = (await client.GetFromJsonAsync<GetRun.Response>($"{url}?timeline={ids[^1]}", Json))!;
        Assert.Equal(ids, linked.Timelines.Select(t => t.ExecutionId));
    }

    [Fact]
    public async Task Findings_default_to_latest_completed_run_and_carry_severity_and_recommendation()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        var critical = seeded.FindingRuns.First(pair => pair.Value == seeded.LatestRunId).Key;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var finding = await db.ResilienceFindings.SingleAsync(row => row.Id == critical);
            finding.Severity = RecommendationSeverity.Critical;
            finding.Outcome = ResilienceFindingOutcome.Degraded;
            var scenario = await db.ChaosScenarios.SingleAsync(row =>
                row.EndpointId == finding.EndpointId && row.ScenarioType == ScenarioType.TimeoutDrop);
            var execution = new ScenarioExecution
            {
                Id = Guid.NewGuid(), TestRunId = finding.TestRunId, EndpointId = finding.EndpointId, ScenarioId = scenario.Id,
                SequenceNo = 1, ScenarioType = ScenarioType.TimeoutDrop, Parameters = JsonDocument.Parse("{}")
            };
            db.Add(execution);
            finding.ScenarioExecutionId = execution.Id;
            db.Add(new Recommendation
            {
                Id = Guid.NewGuid(), TestRunId = finding.TestRunId, ResilienceFindingId = finding.Id, Category = "Idempotency",
                Severity = RecommendationSeverity.Critical, Title = "Persist keys", Description = "Generic",
                Remediation = "Persist the Idempotency-Key.", Evidence = JsonDocument.Parse("{}")
            });
            await db.SaveChangesAsync();
        }

        var url = $"/api/projects/{seeded.ProjectId}/findings";
        var latest = (await client.GetFromJsonAsync<ListFindings.Response>(url, Json))!;

        // The running run has no findings, so the picker offers the two completed runs, newest first.
        Assert.Equal([2, 1], latest.Runs.Select(run => run.Number));
        Assert.Equal(seeded.LatestRunId, latest.Run!.Id);
        Assert.Equal(3, latest.Findings.Count);
        var top = latest.Findings[0];
        Assert.Equal((critical, RecommendationSeverity.Critical, ResilienceFindingOutcome.Degraded), (top.Id, top.Severity, top.Outcome));
        Assert.Equal(new ListFindings.RecommendationInfo("Persist keys", "Persist the Idempotency-Key."), top.Recommendation);
        Assert.Null(latest.Findings[1].Recommendation);
        // ScenarioType comes from the linked execution; a finding without one gets null.
        Assert.Equal(ScenarioType.TimeoutDrop, top.ScenarioType);
        Assert.Null(latest.Findings[1].ScenarioType);
        Assert.NotNull(top.ExecutionId);
        Assert.Null(latest.Findings[1].ExecutionId);

        var older = (await client.GetFromJsonAsync<ListFindings.Response>($"{url}?run={latest.Runs[1].Id}", Json))!;
        Assert.Equal(1, older.Run!.Number);
        Assert.Single(older.Findings);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{url}?run={Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/projects/{seeded.OtherProjectId}/findings")).StatusCode);
    }

    [Fact]
    public async Task Findings_serve_a_requested_run_older_than_the_picker_list()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var seeded = await SeedAsync(factory, client);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var latest = await db.TestRuns.SingleAsync(run => run.Id == seeded.LatestRunId);
            var endpointId = await db.ResilienceFindings.Where(finding => finding.TestRunId == latest.Id)
                .Select(finding => finding.EndpointId).FirstAsync();
            // Enough newer runs with findings to push both seeded completed runs out of the picker.
            for (var i = 0; i < ListFindings.MaxRuns; i++)
            {
                var newer = Run(seeded.ProjectId, latest.ApiSpecId, latest.EnvironmentId, latest.RequestedById,
                    DateTimeOffset.UtcNow.AddMinutes(i + 1), 80);
                db.AddRange(newer, new ResilienceFinding
                {
                    Id = Guid.NewGuid(), TestRunId = newer.Id, EndpointId = endpointId,
                    Outcome = ResilienceFindingOutcome.Passed, Evidence = JsonDocument.Parse("{}")
                });
            }
            await db.SaveChangesAsync();
        }

        var url = $"/api/projects/{seeded.ProjectId}/findings";
        var newest = (await client.GetFromJsonAsync<ListFindings.Response>(url, Json))!;
        Assert.Equal(ListFindings.MaxRuns, newest.Runs.Count);
        Assert.DoesNotContain(newest.Runs, run => run.Id == seeded.LatestRunId);

        var old = (await client.GetFromJsonAsync<ListFindings.Response>($"{url}?run={seeded.LatestRunId}", Json))!;
        Assert.Equal((seeded.LatestRunId, 2), (old.Run!.Id, old.Run.Number));
        Assert.Equal(3, old.Findings.Count);
    }

    [Fact]
    public async Task New_project_has_empty_dashboards()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var created = await (await client.PostAsJsonAsync("/api/projects", new { name = "Empty" }))
            .Content.ReadFromJsonAsync<ProjectResponse>();

        var detail = await client.GetFromJsonAsync<GetProject.Response>($"/api/projects/{created!.Id}", Json);
        var overview = await client.GetFromJsonAsync<GetOverview.Response>("/api/projects/overview", Json);

        Assert.Null(detail!.Latest);
        Assert.Null(detail.Spec);
        Assert.Null(detail.DefaultEnvironment);
        Assert.Empty(detail.RecentRuns);
        Assert.Null(overview!.AverageScore);
        Assert.Equal(0, overview.FailedFindingCount);
        Assert.Null(Assert.Single(overview.RecentProjects).LatestScore);
        var row = Assert.Single((await client.GetFromJsonAsync<List<ListProjects.Row>>("/api/projects", Json))!);
        Assert.Equal((null, 0, null), (row.EnvironmentName, row.ScenarioCount, row.LatestScore));
    }

    private sealed record Seeded(
        Guid ProjectId, Guid OtherProjectId, Guid LatestRunId, Dictionary<Guid, Guid> FindingRuns);

    // Member project: an older scored run (70), the latest scored run (78) and a running run.
    // Non-member project: one scored run that must never leak into the caller's dashboards.
    private static async Task<Seeded> SeedAsync(BackendFactory factory, HttpClient client)
    {
        var created = await (await client.PostAsJsonAsync("/api/projects", new { name = "Payment Gateway" }))
            .Content.ReadFromJsonAsync<ProjectResponse>();
        var projectId = created!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userId = (await db.ProjectMembers.SingleAsync(member => member.ProjectId == projectId)).UserId;
        var now = DateTimeOffset.UtcNow;
        var findingRuns = new Dictionary<Guid, Guid>();

        var spec = Spec(projectId, userId, active: true);
        var oldSpec = Spec(projectId, userId, active: false);
        var environment = new ApiEnvironment
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Name = "Prod-like test", BaseUrl = "https://api.example.test",
            IsDefault = true, CreatedById = userId
        };
        var endpoints = new[] { "/payments", "/payments/{id}", "/refunds" }
            .Select(path => Endpoint(spec.Id, path)).ToArray();
        var scenarios = new[] { ScenarioType.Latency, ScenarioType.TimeoutDrop }.Select(type => new ChaosScenario
        {
            Id = Guid.NewGuid(), EndpointId = endpoints[0].Id, ScenarioType = type, Parameters = JsonDocument.Parse("{}")
        });
        var previous = Run(projectId, spec.Id, environment.Id, userId, now.AddDays(-2), 70);
        var latest = Run(projectId, spec.Id, environment.Id, userId, now.AddDays(-1), 78);
        var running = Run(projectId, spec.Id, environment.Id, userId, now, null);
        running.Status = TestRunStatus.Running;

        db.AddRange(spec, oldSpec, environment, previous, latest, running);
        db.AddRange(endpoints);
        db.Add(Endpoint(oldSpec.Id, "/legacy"));
        db.AddRange(scenarios);
        Finding(previous, endpoints[0], ResilienceFindingOutcome.Failed);
        Finding(latest, endpoints[0], ResilienceFindingOutcome.Failed);
        Finding(latest, endpoints[1], ResilienceFindingOutcome.Failed);
        Finding(latest, endpoints[2], ResilienceFindingOutcome.Passed);
        latest.EvidenceCoverage = 66.67m;
        db.Add(new EndpointResult { TestRunId = latest.Id, EndpointId = endpoints[1].Id, OverallScore = 90, Evidence = JsonDocument.Parse("[]") });
        db.Add(new EndpointResult { TestRunId = latest.Id, EndpointId = endpoints[0].Id, OverallScore = 40, Evidence = JsonDocument.Parse("[]") });
        latest.CategoryScores = JsonSerializer.SerializeToDocument(Scorer.Score(
        [
            (ScoringCategory.Retry, ResilienceFindingOutcome.Passed), (ScoringCategory.Retry, ResilienceFindingOutcome.Degraded),
            (ScoringCategory.Timeout, ResilienceFindingOutcome.Passed)
        ]).Categories, JsonSerializerOptions.Web);

        var other = new Project { Id = Guid.NewGuid(), Name = "Not a member", CreatedById = userId };
        var otherSpec = Spec(other.Id, userId, active: true);
        var otherEnvironment = new ApiEnvironment
        {
            Id = Guid.NewGuid(), ProjectId = other.Id, Name = "Staging", BaseUrl = "https://other.example.test",
            IsDefault = true, CreatedById = userId
        };
        var otherEndpoint = Endpoint(otherSpec.Id, "/other");
        var otherRun = Run(other.Id, otherSpec.Id, otherEnvironment.Id, userId, now.AddHours(-1), 10);
        db.AddRange(other, otherSpec, otherEnvironment, otherEndpoint, otherRun);
        Finding(otherRun, otherEndpoint, ResilienceFindingOutcome.Failed);

        await db.SaveChangesAsync();
        return new Seeded(projectId, other.Id, latest.Id, findingRuns);

        void Finding(TestRun run, ApiEndpoint endpoint, ResilienceFindingOutcome outcome)
        {
            var finding = new ResilienceFinding
            {
                Id = Guid.NewGuid(), TestRunId = run.Id, EndpointId = endpoint.Id, Outcome = outcome,
                Summary = $"{endpoint.Path} {outcome}", Evidence = JsonDocument.Parse("{}")
            };
            findingRuns[finding.Id] = run.Id;
            db.Add(finding);
        }
    }

    private static ApiSpec Spec(Guid projectId, Guid userId, bool active) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, UploadedById = userId, IsActive = active, OpenApiVersion = "3.0.3",
        OriginalDocument = "{}", ParsedDocument = JsonDocument.Parse("{}")
    };

    private static ApiEndpoint Endpoint(Guid specId, string path) => new()
    {
        Id = Guid.NewGuid(), ApiSpecId = specId, Path = path, HttpMethod = "POST",
        Tags = JsonDocument.Parse("[]"), Parameters = JsonDocument.Parse("[]"), Responses = JsonDocument.Parse("{}")
    };

    private static TestRun Run(
        Guid projectId, Guid specId, Guid environmentId, Guid userId, DateTimeOffset at, decimal? score) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, ApiSpecId = specId, EnvironmentId = environmentId,
        RequestedById = userId, RunConfig = JsonDocument.Parse("{}"), CreatedAt = at, StartedAt = at,
        Status = TestRunStatus.Completed, CompletedAt = score is null ? null : at.AddMinutes(5),
        ResilienceScore = score, TotalScenarios = 2, CompletedScenarios = score is null ? 1 : 2
    };
}
