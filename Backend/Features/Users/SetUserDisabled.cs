using Backend.Domain.Entities;
using Backend.Features.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace Backend.Features.Users;

// Command: disables an account (it can't sign in and its sessions end) or enables it again. Project memberships stay.
public static class SetUserDisabled
{
    public sealed record Request(bool Disabled);

    public static async Task<Results<NoContent, NotFound, ValidationProblem, Conflict<string>>> Handle(
        Guid id, Request request, UserManager<User> users)
    {
        if (await UserRules.ActiveAsync(users, id) is not { } user)
            return TypedResults.NotFound();
        if (await UserRules.IsSuperAdminAsync(users, user))
            return TypedResults.Conflict(UserRules.SuperAdminMessage);

        // Sign-in already refuses locked-out accounts, so a lockout that never ends is a disabled account.
        user.LockoutEnabled = true;
        user.LockoutEnd = request.Disabled ? DateTimeOffset.MaxValue : null;
        user.AccessFailedCount = 0;
        user.UpdatedAt = DateTimeOffset.UtcNow;
        var result = await users.UpdateSecurityStampAsync(user);
        return result.Succeeded ? TypedResults.NoContent() : AccountRules.IdentityValidation(result);
    }
}
