using System.Security.Claims;
using Backend.Domain.Enums;
using Backend.Features.Projects;
using Backend.Features.TestRuns;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Environments;

// Command: replaces the project's simulator token on demand, for when it leaked outside ChaosLab.
public static class ReplaceSimulatorToken
{
    public const string NoToken = "No dependency URL is set, so there is no simulator token to replace.";

    public static async Task<Results<NoContent, NotFound, ForbidHttpResult, Conflict<string>>> Handle(
        Guid id, ClaimsPrincipal principal, ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var role = await ProjectAccess.RoleAsync(db, id, principal, cancellationToken);
        if (role is null)
            return TypedResults.NotFound();
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();

        if (!await db.ApiEnvironments.AnyAsync(environment => environment.ProjectId == id && environment.SimulatorToken != null,
                cancellationToken))
            return TypedResults.Conflict(NoToken);
        await DependencySimulator.RotateTokensAsync(db, id, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
