using System.Security.Claims;
using System.Text.Json;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.TestRuns;

// Query: one recorded request of a run, with the evidence the timeline leaves out (FeaturesFlow 2.21): the response headers
// and body the target sent, what the runner was made to see instead, and the fault's own details. The runner redacted
// secrets and dropped cookies before storing any of it (RunExecutor.SendAsync).
public static class GetObservation
{
    public sealed record Response(
        Guid Id,
        DateTimeOffset? CompletedAt,
        long? RequestBytes,
        long? ResponseBytes,
        // As stored: phase, headers, body (the first 16 KB), clientBody and clientHeaders when a fault replaced the answer,
        // and the scenario's own keys (delayMs, mode, copy, key, credential, sent, dependency, dependencyCalls, invariant).
        JsonElement Metadata);

    public static async Task<Results<Ok<Response>, NotFound>> Handle(
        Guid id, Guid runId, Guid observationId, ClaimsPrincipal principal, ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        if (await ProjectAccess.RoleAsync(db, id, principal, cancellationToken) is null)
            return TypedResults.NotFound();

        var observation = await db.HttpObservations.AsNoTracking()
            .Where(row => row.Id == observationId && row.ScenarioExecution.TestRunId == runId
                && row.ScenarioExecution.TestRun.ProjectId == id)
            .Select(row => new { row.Id, row.RequestCompletedAt, row.RequestBytes, row.ResponseBytes, row.Metadata })
            .SingleOrDefaultAsync(cancellationToken);
        return observation is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new Response(observation.Id, observation.RequestCompletedAt,
                observation.RequestBytes, observation.ResponseBytes, observation.Metadata.RootElement.Clone()));
    }
}
