using Backend.Domain.Entities;
using Backend.Infrastructure.Data;
using Backend.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Users;

// Query: every account that has not been deleted, for the SuperAdmin's Team page.
public static class ListUsers
{
    public sealed record Row(
        Guid Id, string UserName, string FirstName, string LastName, string DisplayName, string? Email,
        bool IsSuperAdmin, bool Disabled, bool MustChangePassword, DateTimeOffset CreatedAt);

    public static async Task<Ok<List<Row>>> Handle(
        UserManager<User> users, ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var admins = (await users.GetUsersInRoleAsync(AuthSetup.SuperAdminRole)).Select(admin => admin.Id).ToHashSet();
        var rows = await db.Users.AsNoTracking()
            .Where(user => !user.IsDeleted)
            .OrderBy(user => user.DisplayName)
            .Select(user => new { user.Id, user.UserName, user.Firstname, user.Lastname, user.DisplayName, user.Email,
                user.LockoutEnd, user.MustChangePassword, user.CreatedAt })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(rows.Select(user => new Row(user.Id, user.UserName!, user.Firstname, user.Lastname,
            user.DisplayName, user.Email, admins.Contains(user.Id), UserRules.IsDisabled(user.LockoutEnd),
            user.MustChangePassword, user.CreatedAt)).ToList());
    }
}
