using Backend.Domain.Entities;
using Backend.Features.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace Backend.Features.Users;

// Command: the SuperAdmin sets a new temporary password; the person must change it at next sign-in and is signed out now.
public static class ResetPassword
{
    public sealed record Request(string? Password);

    public static async Task<Results<NoContent, NotFound, ValidationProblem, Conflict<string>>> Handle(
        Guid id, Request request, UserManager<User> users)
    {
        if (string.IsNullOrEmpty(request.Password))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Password is required."] });
        if (await UserRules.ActiveAsync(users, id) is not { } user)
            return TypedResults.NotFound();
        if (await UserRules.IsSuperAdminAsync(users, user))
            return TypedResults.Conflict(UserRules.SuperAdminMessage);

        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
            errors.AddRange((await validator.ValidateAsync(users, user, request.Password)).Errors.Select(error => error.Description));
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [.. errors] });

        user.PasswordHash = users.PasswordHasher.HashPassword(user, request.Password);
        user.MustChangePassword = true;
        user.UpdatedAt = DateTimeOffset.UtcNow;
        // Saves the hash and the flag in the same update that rotates the stamp, which ends every existing session.
        var result = await users.UpdateSecurityStampAsync(user);
        return result.Succeeded ? TypedResults.NoContent() : AccountRules.IdentityValidation(result);
    }
}
