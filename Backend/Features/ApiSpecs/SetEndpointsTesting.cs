using System.Security.Claims;
using Backend.Domain.Enums;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.ApiSpecs;

// Command: sets one testing choice on many endpoints of the active spec at once, all or nothing.
public static class SetEndpointsTesting
{
    public sealed record Request(Guid[]? EndpointIds, EndpointTesting? Testing);

    public static async Task<Results<NoContent, ValidationProblem, NotFound, Conflict<string>, ForbidHttpResult>> Handle(
        Guid id, Request request, ClaimsPrincipal principal, ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var role = await ProjectAccess.RoleAsync(db, id, principal, cancellationToken);
        if (role is null)
            return TypedResults.NotFound();
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();

        var errors = new Dictionary<string, string[]>();
        // The enum converter also accepts numbers, so reject values outside EndpointTesting.
        if (request.Testing is null || !Enum.IsDefined(request.Testing.Value))
            errors["testing"] = ["Testing must be Included, Excluded, or NeverTest."];
        if (request.EndpointIds is not { Length: > 0 })
            errors["endpointIds"] = ["Choose at least one endpoint."];
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        var ids = request.EndpointIds!.Distinct().ToArray();
        var testing = request.Testing!.Value;

        // An id outside the active spec (e.g. replaced by a re-import meanwhile) rolls the whole change back.
        // 409, not 404: retrying the same ids fails again until the page reloads the spec.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await db.ApiEndpoints
            .Where(endpoint => ids.Contains(endpoint.Id) && endpoint.ApiSpec.ProjectId == id && endpoint.ApiSpec.IsActive)
            .ExecuteUpdateAsync(setters => setters.SetProperty(endpoint => endpoint.Testing, testing), cancellationToken);
        if (updated != ids.Length)
            return TypedResults.Conflict("Some endpoints aren't in the current specification. Reload to see it.");

        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
