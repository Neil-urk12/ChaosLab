using System.Security.Claims;
using Backend.Domain.Entities;
using Backend.Domain.Enums;
using Backend.Features.Auth;
using Backend.Features.TestRuns;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Users;

// Command: soft-deletes an account, ends its sessions and removes it from its projects. Its runs and history keep the name.
public static class DeleteUser
{
    public static async Task<Results<NoContent, NotFound, ValidationProblem, Conflict<string>>> Handle(
        Guid id, ClaimsPrincipal principal, UserManager<User> users, ApplicationDbContext db, CancellationToken cancellationToken)
    {
        if (await UserRules.ActiveAsync(users, id) is not { } user)
            return TypedResults.NotFound();
        if (await UserRules.IsSuperAdminAsync(users, user))
            return TypedResults.Conflict(UserRules.SuperAdminMessage);

        // shortcut: check-then-write like MemberRules.IsLastOwnerAsync; a concurrent demotion can still leave a project ownerless.
        var lastOwnerOf = await db.ProjectMembers
            .Where(member => member.UserId == id && member.RemovedAt == null && member.Role == ProjectRole.Owner
                && !db.ProjectMembers.Any(other => other.ProjectId == member.ProjectId && other.UserId != id
                    && other.RemovedAt == null && other.Role == ProjectRole.Owner))
            .Select(member => member.Project.Name)
            .ToListAsync(cancellationToken);
        if (lastOwnerOf.Count > 0)
            return TypedResults.Conflict(
                $"{user.DisplayName} is the only owner of {string.Join(", ", lastOwnerOf)}. Make someone else an owner first.");

        var now = DateTimeOffset.UtcNow;
        var adminId = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
        foreach (var member in await db.ProjectMembers
                     .Where(member => member.UserId == id && member.RemovedAt == null).ToListAsync(cancellationToken))
        {
            if (DependencySimulator.SawToken(member.Role))
                await DependencySimulator.RotateTokensAsync(db, member.ProjectId, cancellationToken);
            member.RemovedAt = now;
            member.RemovedById = adminId;
        }

        user.IsDeleted = true;
        user.DeletedAt = now;
        user.UpdatedAt = now;
        // The store shares this DbContext, so one save covers the memberships, the tokens and the rotated stamp.
        var result = await users.UpdateSecurityStampAsync(user);
        return result.Succeeded ? TypedResults.NoContent() : AccountRules.IdentityValidation(result);
    }
}
