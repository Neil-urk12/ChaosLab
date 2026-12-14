using Backend.Domain.Entities;
using Backend.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace Backend.Features.Users;

internal static class UserRules
{
    public const string SuperAdminMessage = "The SuperAdmin account can't be disabled, deleted or reset here.";

    // Disabling is a lockout with no end; failed sign-ins only lock an account for minutes, so a far-off end means disabled.
    // ProjectAccess.RoleAsync, GetOverview, GetProject and ListProjects repeat this check in a form the query can translate:
    // change all five together.
    public static bool IsDisabled(DateTimeOffset? lockoutEnd) => lockoutEnd > DateTimeOffset.UtcNow.AddYears(1);

    // An account that has not been deleted, or null (callers answer 404).
    public static async Task<User?> ActiveAsync(UserManager<User> users, Guid id) =>
        await users.FindByIdAsync(id.ToString()) is { IsDeleted: false } user ? user : null;

    public static Task<bool> IsSuperAdminAsync(UserManager<User> users, User user) =>
        users.IsInRoleAsync(user, AuthSetup.SuperAdminRole);
}
