using System.Security.Claims;
using Backend.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace Backend.Features.Auth;

// Command: web clears the cookie; mobile rotates the security stamp so every bearer token stops working.
public static class Logout
{
    public static async Task<NoContent> Handle(
        HttpContext context, ClaimsPrincipal principal, UserManager<User> users, SignInManager<User> signIn, ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger(typeof(Logout).FullName!);
        await signIn.SignOutAsync();

        // Rotating the stamp ends every access and refresh token the user holds, on this device and their others:
        // bearer requests check the stamp each time (Program.cs).
        if ((await context.AuthenticateAsync(IdentityConstants.BearerScheme)).Succeeded
            && await users.GetUserAsync(principal) is { } user)
        {
            await users.UpdateSecurityStampAsync(user);
            logger.LogInformation("User {UserId} signed out; bearer tokens revoked.", user.Id);
        }
        else
        {
            logger.LogInformation("User {UserId} signed out.", users.GetUserId(principal));
        }

        return TypedResults.NoContent();
    }
}
