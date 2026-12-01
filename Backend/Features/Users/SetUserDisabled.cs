using Backend.Domain.Entities;
using Backend.Features.Auth;
using Backend.Features.TestRuns;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Users;

// Command: disables an account (it can't sign in and its sessions end) or enables it again. Project memberships stay,
// but disabling replaces the simulator tokens the account could see, as removing it from those projects would.
public static class SetUserDisabled
{
    public sealed record Request(bool Disabled);

    public static async Task<Results<NoContent, NotFound, ValidationProblem, Conflict<string>>> Handle(
        Guid id, Request request, UserManager<User> users, ApplicationDbContext db, CancellationToken cancellationToken)
    {
        if (await UserRules.ActiveAsync(users, id) is not { } user)
            return TypedResults.NotFound();
        if (await UserRules.IsSuperAdminAsync(users, user))
            return TypedResults.Conflict(UserRules.SuperAdminMessage);

        // Only on the change to disabled, so disabling twice doesn't break a target's token a second time.
        if (request.Disabled && !UserRules.IsDisabled(user.LockoutEnd))
            foreach (var member in await db.ProjectMembers
                         .Where(member => member.UserId == id && member.RemovedAt == null).ToListAsync(cancellationToken))
                if (DependencySimulator.SawToken(member.Role))
                    await DependencySimulator.RotateTokensAsync(db, member.ProjectId, cancellationToken);

        // Sign-in already refuses locked-out accounts, so a lockout that never ends is a disabled account.
        user.LockoutEnabled = true;
        user.LockoutEnd = request.Disabled ? DateTimeOffset.MaxValue : null;
        user.AccessFailedCount = 0;
        user.UpdatedAt = DateTimeOffset.UtcNow;
        // The store shares this DbContext, so one save covers the tokens and the rotated stamp.
        var result = await users.UpdateSecurityStampAsync(user);
        return result.Succeeded ? TypedResults.NoContent() : AccountRules.IdentityValidation(result);
    }
}
