using Backend.Domain.Entities;
using Backend.Features.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Backend.Features.Users;

// Command: the SuperAdmin corrects an account's name or email. The username stays as it is.
public static class UpdateUser
{
    public sealed record Request(string? Email, string? FirstName, string? LastName);

    public static async Task<Results<NoContent, NotFound, ValidationProblem>> Handle(
        Guid id, Request request, UserManager<User> users)
    {
        var errors = AccountRules.ValidateProfile(request.Email, request.FirstName, request.LastName);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);
        if (await UserRules.ActiveAsync(users, id) is not { } user)
            return TypedResults.NotFound();

        user.Email = request.Email!.Trim();
        user.Firstname = request.FirstName!.Trim();
        user.Lastname = request.LastName!.Trim();
        user.DisplayName = $"{user.Firstname} {user.Lastname}";
        user.UpdatedAt = DateTimeOffset.UtcNow;
        IdentityResult result;
        try
        {
            result = await users.UpdateAsync(user);
        }
        // Identity doesn't check email uniqueness; the unique index does.
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "EmailIndex" })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["email"] = ["An account with this email already exists."]
            });
        }

        return result.Succeeded ? TypedResults.NoContent() : AccountRules.IdentityValidation(result);
    }
}
