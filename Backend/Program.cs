using System.Security.Claims;
using Backend.Features.ApiSpecs;
using Backend.Features.Auth;
using Backend.Features.Environments;
using Backend.Features.Scenarios;
using Backend.Infrastructure.Security;
using Backend.Features.Projects;
using Backend.Features.TestRuns;
using Backend.Features.Findings;
using Backend.Features.Members;
using Backend.Features.Reports;
using Backend.Features.Users;
using Backend.Infrastructure.Data;
using Backend.Domain.Entities;
using Backend.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

// Local dev only: load .env.local if present; NoClobber keeps real env vars (pod secret) authoritative.
DotNetEnv.Env.NoClobber().Load(".env.local");

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be configured.")));

builder.Services.AddIdentityCore<User>()
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddClaimsPrincipalFactory<AppUserClaimsPrincipalFactory>();
builder.Services.AddAppAuthentication();
builder.Services.AddOptions<BootstrapSetupOptions>()
    .Bind(builder.Configuration.GetSection(BootstrapSetupOptions.SectionName))
    .Validate(options => BootstrapSetupOptions.IsValidPublicUrl(options.PublicUrl),
        "BootstrapSetup:PublicUrl must be an absolute HTTP(S) URL without a query, fragment or credentials.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<BootstrapSetupToken>();
builder.Services.AddHttpClient(ImportSpec.FetchClient, client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.MaxResponseContentBufferSize = SpecDocument.MaxBytes;
}).ConfigurePrimaryHttpMessageHandler(ImportSpec.CreateFetchHandler);
builder.Services.AddTargetClients();
builder.Services.AddSingleton<CredentialProtector>();
builder.Services.AddHttpForwarder();
builder.Services.AddSingleton<DependencySimulator>();
builder.Services.AddHostedService<RunExecutor>();
builder.Services.AddSingleton<ReportStorage>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Saving a credential would otherwise fail later with only a 500 to show for it (NEI-61).
if (!app.Services.GetRequiredService<CredentialProtector>().IsConfigured)
    app.Logger.LogWarning("Credentials:Key is not set to a base64-encoded 32-byte key, so target credentials and secret header values cannot be saved or used. Generate one with `openssl rand -base64 32` and set Credentials__Key (Backend/.env.local, or credentials-key in secret.yaml for the pod).");

await using (var scope = app.Services.CreateAsyncScope())
{
    // On for image installs (compose.yaml) and the dev pod, which have no SDK for `make migrate`; off for the local backend. Runs before the
    // run executor starts with the host.
    if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();

    var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    if (!await roles.RoleExistsAsync(AuthSetup.SuperAdminRole))
    {
        var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BootstrapSetupOptions>>().Value;
        var token = app.Services.GetRequiredService<BootstrapSetupToken>();
        // ANSI colors only in an interactive terminal; pod logs and NO_COLOR get plain text.
        var color = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
        string Paint(string code, string text) => color ? $"\e[{code}m{text}\e[0m" : text;
        var rule = Paint("2", new string('─', 64));
        // The fragment keeps the secret out of frontend HTTP request URLs and ordinary request logs.
        Console.WriteLine($"""

            {rule}
              {Paint("1;33", "First-run setup")}{Paint("2", " · create the SuperAdmin account")}

              {Paint("4;36", token.SetupUrl(options.PublicUrl))}

              {Paint("2", "Expires in one hour. Restart the backend for a new link.")}
            {rule}

            """);
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

// One summary line per request. The path only: a query string can carry tokens, and a simulator path is cut short
// because its token is the route's only key.
app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    await next(context);
    var path = context.Request.Path.StartsWithSegments("/api/simulator") ? "/api/simulator/…" : context.Request.Path.Value;
    app.Logger.LogInformation("{Method} {Path} {StatusCode} {ElapsedMs:0}ms", context.Request.Method, path,
        context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
});
// A credential two people saved at once (NEI-84). Other rows also raise this when one was deleted underneath a save;
// those stay 500s, since this message would be wrong for them.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (DbUpdateConcurrencyException exception) when (!context.Response.HasStarted
        && exception.Entries.All(entry => entry.Entity is AuthProfile))
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync("Someone else changed this credential at the same time. Reload and try again.");
    }
});
app.UseHttpsRedirection();
// The built web app in wwwroot (only in the image; development uses Vite). Served before authentication, so no sign-in.
// Default files serve "/", which the fallback's catch-all below does not match.
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
// A bearer access token carries the security stamp, but the bearer handler never checks it, so a disabled, deleted or
// reset account's token would work until it expired, up to 15 minutes (NEI-98). Check it on every bearer request and
// treat a stale token as signed out: protected endpoints answer 401, and anonymous ones, such as signing in again,
// still work. The cookie is rechecked every minute by Identity's own validator. Costs one user lookup per request.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true
        && context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal)
        && await context.RequestServices.GetRequiredService<SignInManager<User>>().ValidateSecurityStampAsync(context.User)
            is not { IsDeleted: false })
        context.User = new ClaimsPrincipal(new ClaimsIdentity());

    await next(context);
});
app.UseAuthorization();

var api = app.MapGroup("/api");
api.MapAuthEndpoints();
api.MapProjectEndpoints();
api.MapApiSpecEndpoints();
api.MapScenarioEndpoints();
api.MapEnvironmentEndpoints();
api.MapTestRunEndpoints();
api.MapFindingEndpoints();
api.MapReportEndpoints();
api.MapMemberEndpoints();
api.MapUserEndpoints();

// Every page path outside /api gets the app's index.html, which routes in the browser. Unknown /api paths get no page:
// 401 signed out (the fallback policy applies where no endpoint matches, so real routes don't show), 404 signed in.
app.MapFallbackToFile("{*path:regex(^(?!api(/|$))):nonfile}", "index.html").AllowAnonymous();

app.Run();

// Expose the top-level entry point to WebApplicationFactory integration tests.
public partial class Program { }
