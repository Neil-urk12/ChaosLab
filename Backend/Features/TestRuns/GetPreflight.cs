using System.Security.Claims;
using Backend.Domain.Entities;
using Backend.Domain.Enums;
using Backend.Features.ApiSpecs;
using Backend.Features.Environments;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.TestRuns;

// Query: the checks shown before a run is configured (FeaturesFlow 2.15 step 3). It probes the default
// environment's base URL and reports each security scheme's last credential validation without re-validating.
// Blockers lists what stops a run from starting; credential problems are warnings only, since a stored
// validation can be stale and some operations need no credential.
public static class GetPreflight
{
    public sealed record Response(
        Target? Target, Reachability? Reachability, List<CredentialCheck> Credentials, Spec? Spec,
        string ScoringVersion, List<string> Blockers, List<Skip> Skips, List<Unfillable> Unfillable);

    public sealed record Skip(Guid ScenarioId, string Reason);

    // An included endpoint whose request the runner can't build, so each of its scenarios that isn't skipped fails.
    public sealed record Unfillable(Guid EndpointId, string Reason);

    public sealed record Target(string Name, string BaseUrl, EnvironmentKind Kind, bool Authorized, string? ResetRequest);

    public sealed record Reachability(bool Reachable, int? Status, string? Error, long ElapsedMs);

    public sealed record CredentialCheck(
        string Scheme, bool Configured, bool? Valid, string? Validation, DateTimeOffset? ValidatedAt);

    public sealed record Spec(string OpenApiVersion, int OperationCount, int NeverTestCount);

    public static async Task<Results<Ok<Response>, NotFound, ForbidHttpResult>> Handle(
        Guid id, ClaimsPrincipal principal, ApplicationDbContext db, IHttpClientFactory httpClientFactory,
        CancellationToken cancellationToken)
    {
        var role = await ProjectAccess.RoleAsync(db, id, principal, cancellationToken);
        if (role is null)
            return TypedResults.NotFound();
        // Viewers cannot start runs or make the server send requests.
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();

        var environment = await db.ApiEnvironments.AsNoTracking().Include(environment => environment.AuthProfiles)
            .SingleOrDefaultAsync(environment => environment.ProjectId == id && environment.IsDefault, cancellationToken);
        // shortcut: loads the whole parsed document like GetSpec; project it in SQL if specs get large.
        var active = await db.ApiSpecs.AsNoTracking().Where(spec => spec.ProjectId == id && spec.IsActive)
            .Select(spec => new
            {
                spec.Id, spec.ParsedDocument, spec.OpenApiVersion, Operations = spec.Endpoints.Count,
                NeverTest = spec.Endpoints.Count(endpoint => endpoint.Testing == EndpointTesting.NeverTest)
            })
            .SingleOrDefaultAsync(cancellationToken);
        var spec = active is null ? null : new Spec(active.OpenApiVersion, active.Operations, active.NeverTest);

        var reachability = environment is null ? null : await ProbeAsync(environment, httpClientFactory, cancellationToken);

        // Only schemes that an included operation uses matter for the run.
        var included = await db.ApiEndpoints.AsNoTracking()
            .Where(endpoint => endpoint.ApiSpec.ProjectId == id && endpoint.ApiSpec.IsActive && endpoint.Testing == EndpointTesting.Included)
            .Select(endpoint => new
            {
                endpoint.Id, Operation = endpoint.HttpMethod + " " + endpoint.Path, endpoint.Parameters,
                endpoint.RequestBodySchema, endpoint.TestValues
            })
            .ToListAsync(cancellationToken);
        var schemes = active is null ? [] : await SchemeInfo.ForSpecAsync(db, active.Id, active.ParsedDocument.RootElement, cancellationToken);
        var credentials = schemes
            .Where(scheme => included.Any(endpoint => scheme.Operations.Contains(endpoint.Operation)))
            .Select(scheme =>
            {
                var profile = environment?.AuthProfiles.SingleOrDefault(profile => profile.Name == scheme.Name);
                if (profile is null || profile.AuthType == AuthType.None || profile.SecretCipherText is null)
                    return new CredentialCheck(scheme.Name, false, null, null, null);
                var config = CredentialConfig.From(profile.PublicConfig);
                return new CredentialCheck(scheme.Name, true, config.Valid, config.Validation, config.ValidatedAt);
            })
            .ToList();

        // The included scenarios the runner will skip for a gap in the settings, as it decides it. The page warns when
        // one is selected, since a run with a skipped scenario is not scored.
        var skips = new List<Skip>();
        if (active is not null && environment is not null)
        {
            var scenarios = await db.ChaosScenarios.AsNoTracking()
                .Where(scenario => scenario.Endpoint.ApiSpecId == active.Id && scenario.Endpoint.Testing == EndpointTesting.Included)
                .Select(scenario => new { scenario.Id, scenario.ScenarioType, scenario.Parameters, scenario.Endpoint.SecurityRequirements })
                .ToListAsync(cancellationToken);
            foreach (var scenario in scenarios)
            {
                var chosen = RunExecutor.ChooseCredentials(
                    RunExecutor.Requirements(scenario.SecurityRequirements, active.ParsedDocument.RootElement), schemes, environment.AuthProfiles);
                if (RunExecutor.SkipReason(scenario.ScenarioType, scenario.Parameters.RootElement, environment,
                        chosen.Count > 0, chosen.Any(credential => credential.Profile.ForbiddenCipherText is not null)) is { } reason)
                    skips.Add(new Skip(scenario.Id, reason));
            }
        }

        // The same check and message as the runner's (RunExecutor.Prepare). A failed scenario leaves the run unscored too.
        var unfillable = included
            .Select(endpoint => (endpoint.Id, TestValues.Fill(active!.ParsedDocument.RootElement, endpoint.Parameters.RootElement,
                endpoint.RequestBodySchema?.RootElement, endpoint.TestValues?.RootElement).Missing))
            .Where(endpoint => endpoint.Missing.Count > 0)
            .Select(endpoint => new Unfillable(endpoint.Id, TestValues.RunnerMessage(endpoint.Missing[0])))
            .ToList();

        return TypedResults.Ok(new Response(
            environment is null ? null : new Target(environment.Name, environment.BaseUrl, environment.Kind,
                environment.AuthorizationConfirmedAt is not null, environment.ResetRequest),
            reachability, credentials, spec, CreateRun.ScoringVersion,
            Blockers(environment, reachability, spec is not null, included.Count > 0), skips, unfillable));
    }

    // Problems that stop a run from being created; CreateRun re-checks them.
    public static List<string> Blockers(ApiEnvironment? environment, Reachability? reachability, bool hasSpec, bool hasIncluded)
    {
        var blockers = new List<string>();
        if (!hasSpec)
            blockers.Add("Import an OpenAPI specification first.");
        else if (!hasIncluded)
            blockers.Add("No endpoints are included. Include some on the API specification tab.");
        if (environment is null)
            blockers.Add("Configure a target environment in Settings first.");
        else if (environment.AuthorizationConfirmedAt is null)
            blockers.Add("Confirm in Settings that you may test this target and that it is not production.");
        else if (reachability is { Reachable: false })
            blockers.Add($"The target is unreachable: {reachability.Error ?? "no response"}");
        return blockers;
    }

    // One GET to the base URL, like CheckConnection. Any HTTP response counts as reachable.
    // Capped at 30 s like CheckConnection: the target's own timeout (up to 300 s) would leave the page waiting.
    public static async Task<Reachability> ProbeAsync(
        ApiEnvironment environment, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken)
    {
        if (TargetClient.ValidateBaseUrl(environment.BaseUrl, out var url) is { } error)
            return new Reachability(false, null, error, 0);
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        var probe = await TargetClient.SendAsync(httpClientFactory, message, environment.VerifyTls,
            Math.Min(environment.RequestTimeoutSeconds, 30), cancellationToken);
        return new Reachability(probe.Status is not null, probe.Status, probe.Error, probe.ElapsedMs);
    }
}
