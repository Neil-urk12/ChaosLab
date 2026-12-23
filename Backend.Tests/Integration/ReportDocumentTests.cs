using System.Globalization;
using System.Text.Json;
using Backend.Domain.Enums;
using Backend.Features.Findings;
using Backend.Features.Reports;
using Backend.Features.TestRuns;

namespace Backend.Tests.Integration;

// Renders the sections a real run in ReportEndpointTests does not reach (scores, endpoints, timelines, the previous run,
// runner-only faults), so a layout error in any of them fails here rather than in a user's request.
public sealed class ReportDocumentTests
{
    [Fact]
    public void Renders_a_scored_run_with_every_section()
    {
        var at = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);
        var events = Enumerable.Range(1, 3).Select(attempt => new GetRun.Event(
            Guid.NewGuid(), attempt, "GET", "/orders/1", at.AddSeconds(attempt), 120, 503, attempt == 3 ? null : 200,
            ObservationOutcomeType.ModifiedResponse, null, attempt == 3 ? "recovery" : "fault")).ToList();
        var run = new GetRun.Response(
            Guid.NewGuid(), 12, TestRunStatus.Completed, "Staging", "Test User", at, at, at.AddMinutes(2), 2, 2, 0,
            62.5m, 80m,
            [
                new(ScoringCategory.Timeout, 20, 100m, 1, 0),
                new(ScoringCategory.Retry, 15, 0m, 1, 1),
                new(ScoringCategory.RateLimit, 10, null, 0, 0)
            ],
            [new("GET", "/orders/{id}", 50m)], "1.0", "One scenario hit a runner error.",
            new GetRun.Previous(Guid.NewGuid(), 11, 70m),
            [new(Guid.NewGuid(), "GET", "/orders/{id}", ScenarioType.ServerErrorStorm, ScenarioOutcome.Failed, null, at, events)],
            [new(ScenarioExecutionStatus.Failed, null, 1)], 3, 0, null, null);
        var evidence = JsonSerializer.SerializeToElement(new
        {
            expected = "The target recovers after the storm.",
            observed = "The target answered 500.",
            interpretation = new { suggests = "No recovery observed.", notProven = "How a client retries." },
            facts = new[] { new { label = "Attempt 1 · fault", value = "500 in 12 ms" } }
        });
        List<ListFindings.Row> findings =
        [
            new(Guid.NewGuid(), RecommendationSeverity.High, ResilienceFindingOutcome.Failed, ResiliencePattern.Retry,
                ScoringCategory.Retry, "GET", "/orders/{id}", null, null, ScenarioType.ServerErrorStorm, "The target failed during the storm",
                evidence, new ListFindings.RecommendationInfo("Limit retries", "Use bounded retries with backoff and jitter.")),
            // A finding saved before evidence had a fixed shape.
            new(Guid.NewGuid(), RecommendationSeverity.Info, ResilienceFindingOutcome.Passed, ResiliencePattern.Timeout,
                null, "GET", "/orders/{id}", null, null, null, "Answered normally", JsonSerializer.SerializeToElement("legacy"), null)
        ];
        var data = new ReportData("Orders & Billing", "Orders", "1.0", "3.0.3", run,
            JsonSerializer.SerializeToElement(new { concurrency = 2, target = new { baseUrl = "https://staging.example.test" } }),
            findings, "Test User", at);

        var pdf = ReportDocument.Render(data);

        Assert.Equal("%PDF"u8.ToArray(), pdf[..4]);
    }

    // The score leaves severity out (PROJECT.md 25, decision 10), so the report states it beside the score.
    [Fact]
    public void Counts_failed_and_degraded_findings_by_severity_worst_first()
    {
        ListFindings.Row Finding(RecommendationSeverity severity, ResilienceFindingOutcome outcome) => new(Guid.NewGuid(), severity, outcome,
            ResiliencePattern.Retry, ScoringCategory.Retry, "GET", "/orders", null, null, null, "", JsonSerializer.SerializeToElement(new { }), null);

        Assert.Equal("Failed and degraded findings by severity: 1 Critical, 2 High, 1 Medium", ReportDocument.SeverityCounts(
        [
            Finding(RecommendationSeverity.High, ResilienceFindingOutcome.Failed), Finding(RecommendationSeverity.Medium, ResilienceFindingOutcome.Degraded),
            Finding(RecommendationSeverity.Critical, ResilienceFindingOutcome.Failed), Finding(RecommendationSeverity.High, ResilienceFindingOutcome.Failed),
            Finding(RecommendationSeverity.Info, ResilienceFindingOutcome.Passed), Finding(RecommendationSeverity.Info, ResilienceFindingOutcome.Inconclusive)
        ]));
        Assert.Null(ReportDocument.SeverityCounts([Finding(RecommendationSeverity.Info, ResilienceFindingOutcome.Passed)]));
    }

    // Matches the results page: shown from half the requests rejected, never for a run with none.
    [Theory]
    [InlineData(6, 2, null)]
    [InlineData(6, 3, "The target rejected 3 of 6 requests with 401 or 403, so most findings could not be judged. Check the credentials in the project's Settings.")]
    [InlineData(0, 0, null)]
    public void Notes_a_run_whose_requests_the_target_mostly_rejected(int requests, int rejected, string? expected)
    {
        var run = new GetRun.Response(Guid.NewGuid(), 1, TestRunStatus.Completed, "Staging", "Test User", DateTimeOffset.UnixEpoch, null, null,
            0, 0, 0, null, null, null, [], "1.0", null, null, [], [], requests, rejected, null, null);

        Assert.Equal(expected, ReportDocument.RejectedNote(run));
    }

    // Each score is shown to one decimal, so the change is worked out from the shown values and always matches them.
    [Theory]
    [InlineData("70.44", "70.56", "+0.2")]
    [InlineData("70.56", "70.44", "-0.2")]
    [InlineData("70.45", "70.54", "0")]
    [InlineData("70", "80", "+10")]
    [InlineData("80", "62.5", "-17.5")]
    public void Works_out_the_change_since_the_previous_run_from_the_shown_scores(string previous, string current, string expected) =>
        Assert.Equal(expected, ReportDocument.ScoreChange(
            decimal.Parse(previous, CultureInfo.InvariantCulture), decimal.Parse(current, CultureInfo.InvariantCulture)));
}
