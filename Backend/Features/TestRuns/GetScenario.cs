using System.Security.Claims;
using System.Text.Json;
using Backend.Domain.Enums;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.TestRuns;

// Query: one scenario execution of a run, whatever its outcome (FeaturesFlow 2.20): its fault, its invariants and every
// recorded request. Its findings come from the findings query (GET /projects/{id}/findings?run=), which the page filters.
public static class GetScenario
{
    public sealed record Response(
        Guid RunId,
        // Same per-project creation-order numbering as ListRuns.
        int RunNumber,
        ScenarioExecutionStatus Status,
        DateTimeOffset? StartedAt,
        // As snapshotted when the run was created.
        JsonElement Parameters,
        JsonElement Invariants,
        GetRun.Timeline Timeline);

    public static async Task<Results<Ok<Response>, NotFound>> Handle(
        Guid id, Guid runId, Guid executionId, ClaimsPrincipal principal, ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        if (await ProjectAccess.RoleAsync(db, id, principal, cancellationToken) is null)
            return TypedResults.NotFound();

        var executions = db.ScenarioExecutions.AsNoTracking()
            .Where(execution => execution.Id == executionId && execution.TestRunId == runId && execution.TestRun.ProjectId == id);
        var execution = await executions
            .Select(execution => new
            {
                RunNumber = db.TestRuns.Count(other => other.ProjectId == id && (other.CreatedAt < execution.TestRun.CreatedAt
                    || (other.CreatedAt == execution.TestRun.CreatedAt && other.Id.CompareTo(execution.TestRunId) <= 0))),
                execution.Status, execution.StartedAt, execution.Parameters, execution.Invariants
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (execution is null)
            return TypedResults.NotFound();

        var timeline = await executions.Select(GetRun.ToTimeline).SingleAsync(cancellationToken);
        return TypedResults.Ok(new Response(runId, execution.RunNumber, execution.Status, execution.StartedAt,
            execution.Parameters.RootElement.Clone(), execution.Invariants.RootElement.Clone(), timeline));
    }
}
