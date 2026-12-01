using System.Security.Claims;
using Backend.Domain.Entities;
using Backend.Domain.Enums;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Backend.Infrastructure.Security;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Environments;

// Command: sets or removes one of a credential's optional extras for Authentication Expiry. "expired" is a real
// expired token or key, which ChaosLab can't make from outside; "forbidden" is the credential of an account that
// can sign in but has no access to the operations. Both are of the credential's own type and are encrypted like it.
public static class SaveCredentialExtra
{
    public sealed record Request(string? Secret, string? Username);

    public const string NeedsCredential = "Save this scheme's credential before adding an expired or forbidden one.";
    public const string NoExpiredBasic = "Basic credentials have no expired form. Use an account without access instead.";

    public static async Task<Results<NoContent, ValidationProblem, NotFound, ForbidHttpResult, Conflict<string>>> Handle(
        Guid id, string scheme, string extra, Request request, ClaimsPrincipal principal, ApplicationDbContext db,
        CredentialProtector protector, TimeProvider time, CancellationToken cancellationToken)
    {
        var (role, profile) = await FindAsync(id, scheme, extra, principal, db, cancellationToken);
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();
        if (profile is null)
            return TypedResults.NotFound();
        if (profile.AuthType == AuthType.None || profile.SecretCipherText is null)
            return TypedResults.Conflict(NeedsCredential);
        if (extra == "expired" && profile.AuthType == AuthType.Basic)
            return TypedResults.Conflict(NoExpiredBasic);

        var username = request.Username?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrEmpty(request.Secret))
            errors["secret"] = [profile.AuthType == AuthType.Basic ? "Enter a password." : "Enter the secret."];
        else if (SaveCredential.SecretError(profile.AuthType, request.Secret) is { } badSecret)
            errors["secret"] = [badSecret];
        if (profile.AuthType == AuthType.Basic && SaveCredential.BadUsername(username))
            errors["username"] = [SaveCredential.UsernameError];
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        var config = CredentialConfig.From(profile.PublicConfig);
        var cipherText = protector.Protect(request.Secret!, profile.Id);
        var hint = CredentialProtector.Hint(request.Secret!);
        if (extra == "expired")
        {
            profile.ExpiredCipherText = cipherText;
            config = config with { ExpiredHint = hint };
        }
        else
        {
            profile.ForbiddenCipherText = cipherText;
            config = config with { ForbiddenHint = hint, ForbiddenUsername = profile.AuthType == AuthType.Basic ? username : null };
        }
        profile.PublicConfig = config.ToDocument();
        profile.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    public static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Remove(
        Guid id, string scheme, string extra, ClaimsPrincipal principal, ApplicationDbContext db, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var (role, profile) = await FindAsync(id, scheme, extra, principal, db, cancellationToken);
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();
        if (profile is null)
            return TypedResults.NotFound();
        var config = CredentialConfig.From(profile.PublicConfig);
        if (extra == "expired")
        {
            profile.ExpiredCipherText = null;
            config = config with { ExpiredHint = null };
        }
        else
        {
            profile.ForbiddenCipherText = null;
            config = config with { ForbiddenHint = null, ForbiddenUsername = null };
        }
        profile.PublicConfig = config.ToDocument();
        profile.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    // No profile answers 404: an unknown extra, a project the caller isn't in, or a scheme without a credential.
    private static async Task<(ProjectRole? Role, AuthProfile? Profile)> FindAsync(
        Guid id, string scheme, string extra, ClaimsPrincipal principal, ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var role = extra is "expired" or "forbidden" ? await ProjectAccess.RoleAsync(db, id, principal, cancellationToken) : null;
        if (role is null or ProjectRole.Viewer)
            return (role, null);
        return (role, await db.AuthProfiles.SingleOrDefaultAsync(profile => profile.Name == scheme
            && profile.Environment.ProjectId == id && profile.Environment.IsDefault, cancellationToken));
    }
}
