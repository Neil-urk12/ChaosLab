using System.Security.Claims;
using Backend.Domain.Enums;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.ApiSpecs;

// Command: chooses whether runs may call an endpoint of the active spec.
public static class SetEndpointTesting
{
    public sealed record Request(EndpointTesting? Testing);

    public static async Task<Results<NoContent, ValidationProblem, NotFound, Conflict<string>, ForbidHttpResult>> Handle(
        Guid id, Guid endpointId, Request request, ClaimsPrincipal principal, ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var role = await ProjectAccess.RoleAsync(db, id, principal, cancellationToken);
        if (role is null)
            return TypedResults.NotFound();
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();
        // The enum converter also accepts numbers, so reject values outside EndpointTesting.
        if (request.Testing is not { } testing || !Enum.IsDefined(testing))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                { ["testing"] = ["Testing must be Included, Excluded, or NeverTest."] });

        var endpoint = await db.ApiEndpoints.SingleOrDefaultAsync(endpoint => endpoint.Id == endpointId
            && endpoint.ApiSpec.ProjectId == id && endpoint.ApiSpec.IsActive, cancellationToken);
        // 409, not 404: the id is usually from a spec a re-import replaced, and retrying it fails until a reload.
        if (endpoint is null)
            return TypedResults.Conflict("This endpoint isn't in the current specification. Reload to see it.");

        endpoint.Testing = testing;
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
