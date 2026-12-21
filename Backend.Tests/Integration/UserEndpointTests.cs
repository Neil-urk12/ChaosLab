using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Backend.Features.Auth;
using Backend.Features.Projects;
using Backend.Features.Users;
using Backend.Tests.Infrastructure;

namespace Backend.Tests.Integration;

[Collection(PostgreSqlCollection.Name)]
public sealed class UserEndpointTests(PostgreSqlFixture postgres)
{
    private const string TemporaryPassword = "Tt3#temporary-password";

    private static object NewUser(string username = "priya", string email = "priya@example.test") => new
    {
        username, email, firstName = "Priya", lastName = "Nair", password = TemporaryPassword
    };

    [Fact]
    public async Task SuperAdmin_creates_an_account_that_must_change_its_password_and_can_join_a_project()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var admin = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());

        var created = await admin.PostAsJsonAsync("/api/users", NewUser());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var user = (await created.Content.ReadFromJsonAsync<CreateUser.Response>())!;
        Assert.Equal(("priya", "Priya Nair"), (user.UserName, user.DisplayName));

        // Duplicates are validation errors, matched case-insensitively.
        var duplicateName = await admin.PostAsJsonAsync("/api/users", NewUser("PRIYA", "other@example.test"));
        Assert.Equal(HttpStatusCode.BadRequest, duplicateName.StatusCode);
        Assert.Contains("\"username\"", await duplicateName.Content.ReadAsStringAsync());
        var duplicateEmail = await admin.PostAsJsonAsync("/api/users", NewUser("other", "PRIYA@example.test"));
        Assert.Equal(HttpStatusCode.BadRequest, duplicateEmail.StatusCode);
        Assert.Contains("\"email\"", await duplicateEmail.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/users", new { username = "x", email = "not-an-email" })).StatusCode);

        // The new user is held at the password change until they make it.
        using var priya = TestAuth.CreateClient(factory);
        Assert.Equal(HttpStatusCode.OK, (await priya.PostAsJsonAsync("/api/auth/login",
            new { identifier = "priya", password = TemporaryPassword })).StatusCode);
        Assert.True((await priya.GetFromJsonAsync<CurrentUser.Response>("/api/auth/me"))!.MustChangePassword);
        Assert.Equal(HttpStatusCode.Forbidden, (await priya.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await priya.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = TemporaryPassword, newPassword = TestAuth.ChangedPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await priya.GetAsync("/api/projects")).StatusCode);

        // A regular user can't create accounts; an anonymous caller isn't signed in.
        Assert.Equal(HttpStatusCode.Forbidden, (await priya.PostAsJsonAsync("/api/users", NewUser("third", "third@example.test"))).StatusCode);
        using var anonymous = TestAuth.CreateClient(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/users", NewUser("third", "third@example.test"))).StatusCode);

        var project = await (await admin.PostAsJsonAsync("/api/projects", new { name = "Payments" }))
            .Content.ReadFromJsonAsync<ProjectResponse>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/projects/{project!.Id}/members",
            new { userId = user.Id, role = "Viewer" })).StatusCode);
    }

    private sealed record TokenResponse(string AccessToken, string RefreshToken, long ExpiresIn);

    // Creates Priya, has her choose her own password, and returns her id and a mobile refresh token.
    private static async Task<(Guid Id, string RefreshToken)> CreatePriyaAsync(BackendFactory factory, HttpClient admin)
    {
        var created = await (await admin.PostAsJsonAsync("/api/users", NewUser())).Content.ReadFromJsonAsync<CreateUser.Response>();
        using var priya = TestAuth.CreateClient(factory);
        await priya.PostAsJsonAsync("/api/auth/login", new { identifier = "priya", password = TemporaryPassword });
        Assert.Equal(HttpStatusCode.NoContent, (await priya.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = TemporaryPassword, newPassword = TestAuth.ChangedPassword })).StatusCode);
        return (created!.Id, await RefreshTokenAsync(priya, TestAuth.ChangedPassword));
    }

    private static async Task<string> RefreshTokenAsync(HttpClient client, string password)
    {
        var token = await client.PostAsJsonAsync("/api/auth/token", new { identifier = "priya", password });
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        return (await token.Content.ReadFromJsonAsync<TokenResponse>())!.RefreshToken;
    }

    private static async Task<HttpStatusCode> RefreshAsync(HttpClient client, string refreshToken) =>
        (await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken })).StatusCode;

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string password) =>
        (await client.PostAsJsonAsync("/api/auth/login", new { identifier = "priya", password })).StatusCode;

    [Fact]
    public async Task SuperAdmin_lists_edits_and_resets_accounts()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        var adminRequest = TestAuth.ValidAdmin();
        using var admin = await TestAuth.SignedInAdminAsync(factory, adminRequest);
        var (id, refreshToken) = await CreatePriyaAsync(factory, admin);
        using var client = TestAuth.CreateClient(factory);

        var rows = (await admin.GetFromJsonAsync<List<ListUsers.Row>>("/api/users"))!;
        Assert.True(rows.Single(row => row.UserName == adminRequest.Username).IsSuperAdmin);
        var priya = rows.Single(row => row.Id == id);
        Assert.Equal((false, false, false), (priya.IsSuperAdmin, priya.Disabled, priya.MustChangePassword));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/users/{id}",
            new { email = "priya.nair@example.test", firstName = "Priya", lastName = "Nair-Shah" })).StatusCode);
        priya = (await admin.GetFromJsonAsync<List<ListUsers.Row>>("/api/users"))!.Single(row => row.Id == id);
        Assert.Equal(("priya.nair@example.test", "Priya Nair-Shah"), (priya.Email, priya.DisplayName));
        // The new email signs in; another account's email is a validation error.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login",
            new { identifier = "priya.nair@example.test", password = TestAuth.ChangedPassword })).StatusCode);
        var taken = await admin.PatchAsJsonAsync($"/api/users/{id}", new { email = adminRequest.Email!.ToUpperInvariant(), firstName = "P", lastName = "N" });
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
        Assert.Contains("\"email\"", await taken.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsJsonAsync($"/api/users/{Guid.NewGuid()}",
            new { email = "x@example.test", firstName = "X", lastName = "Y" })).StatusCode);

        // A weak password is refused; a reset ends her sessions and holds her at the password change.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/users/{id}/password", new { password = "weak" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/users/{id}/password", new { password = TemporaryPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshAsync(client, refreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, TestAuth.ChangedPassword));
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, TemporaryPassword));
        Assert.True((await client.GetFromJsonAsync<CurrentUser.Response>("/api/auth/me"))!.MustChangePassword);

        // The SuperAdmin's own account can't be reset, disabled or deleted here.
        var adminId = rows.Single(row => row.IsSuperAdmin).Id;
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/users/{adminId}/password", new { password = TemporaryPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/users/{adminId}/disabled", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/users/{adminId}")).StatusCode);
    }

    [Fact]
    public async Task Disabled_account_cannot_sign_in_until_enabled_and_only_the_SuperAdmin_manages_accounts()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var admin = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (id, refreshToken) = await CreatePriyaAsync(factory, admin);
        using var client = TestAuth.CreateClient(factory);

        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, TestAuth.ChangedPassword));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/users/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{id}/disabled", new { disabled = true })).StatusCode);
        Assert.True((await admin.GetFromJsonAsync<List<ListUsers.Row>>("/api/users"))!.Single(row => row.Id == id).Disabled);
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshAsync(client, refreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, TestAuth.ChangedPassword));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{id}/disabled", new { disabled = false })).StatusCode);
        Assert.False((await admin.GetFromJsonAsync<List<ListUsers.Row>>("/api/users"))!.Single(row => row.Id == id).Disabled);
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, TestAuth.ChangedPassword));
    }

    [Fact]
    public async Task Disabling_an_account_replaces_the_simulator_tokens_it_could_see_once()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var admin = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (id, _) = await CreatePriyaAsync(factory, admin);
        using var client = TestAuth.CreateClient(factory);
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, TestAuth.ChangedPassword));
        var project = (await (await client.PostAsJsonAsync("/api/projects", new { name = "Payments" }))
            .Content.ReadFromJsonAsync<ProjectResponse>())!;
        var url = $"/api/projects/{project.Id}/environment";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(url, new
            { baseUrl = "https://api.test/v1", kind = "Staging", requestTimeoutSeconds = 30, verifyTls = true, authorized = true, dependencyUrl = "https://ledger.test" })).StatusCode);
        var adminId = (await admin.GetFromJsonAsync<CurrentUser.Response>("/api/auth/me"))!.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/projects/{project.Id}/members",
            new { userId = adminId, role = "Owner" })).StatusCode);
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
        async Task<string?> TokenAsync() =>
            (await admin.GetFromJsonAsync<Backend.Features.Environments.GetEnvironment.Response>(url, json))!.Target!.SimulatorToken;
        async Task SetDisabledAsync(bool disabled) => Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/users/{id}/disabled", new { disabled })).StatusCode);

        var before = await TokenAsync();
        Assert.NotNull(before);
        await SetDisabledAsync(true);
        var disabled = await TokenAsync();
        Assert.NotNull(disabled);
        Assert.NotEqual(before, disabled);
        // Its session is still valid for up to a minute, but the project, and with it the new token, is already gone.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/projects/{project.Id}")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<ListProjects.Row>>("/api/projects"))!);
        Assert.Equal(0, (await client.GetFromJsonAsync<GetOverview.Response>("/api/projects/overview", json))!.ProjectCount);

        // Disabling again, or enabling, leaves the new token alone.
        await SetDisabledAsync(true);
        Assert.Equal(disabled, await TokenAsync());
        await SetDisabledAsync(false);
        Assert.Equal(disabled, await TokenAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Deleting_an_account_ends_its_sessions_and_memberships_but_not_a_projects_last_owner()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        var adminRequest = TestAuth.ValidAdmin();
        using var admin = await TestAuth.SignedInAdminAsync(factory, adminRequest);
        var (id, refreshToken) = await CreatePriyaAsync(factory, admin);
        using var client = TestAuth.CreateClient(factory);
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, TestAuth.ChangedPassword));
        var project = (await (await client.PostAsJsonAsync("/api/projects", new { name = "Payments" }))
            .Content.ReadFromJsonAsync<ProjectResponse>())!;

        var refused = await admin.DeleteAsync($"/api/users/{id}");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Payments", await refused.Content.ReadAsStringAsync());

        var adminId = (await admin.GetFromJsonAsync<CurrentUser.Response>("/api/auth/me"))!.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/projects/{project.Id}/members",
            new { userId = adminId, role = "Owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshAsync(client, refreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, TestAuth.ChangedPassword));
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<ListUsers.Row>>("/api/users"))!, row => row.Id == id);
        var team = (await admin.GetFromJsonAsync<Backend.Features.Members.ListMembers.Response>($"/api/projects/{project.Id}/members",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            }))!;
        Assert.DoesNotContain(team.Members, member => member.UserId == id);
        Assert.Contains(team.Removed, member => member.UserId == id);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/users/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("delete")]
    [InlineData("reset")]
    public async Task Disabling_deleting_or_resetting_an_account_ends_its_bearer_token_at_once(string action)
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var admin = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var (id, _) = await CreatePriyaAsync(factory, admin);
        using var mobile = TestAuth.CreateClient(factory);
        var token = await mobile.PostAsJsonAsync("/api/auth/token", new { identifier = "priya", password = TestAuth.ChangedPassword });
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        mobile.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", (await token.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await mobile.GetAsync("/api/projects")).StatusCode);

        var changed = action switch
        {
            "disable" => await admin.PutAsJsonAsync($"/api/users/{id}/disabled", new { disabled = true }),
            "delete" => await admin.DeleteAsync($"/api/users/{id}"),
            _ => await admin.PostAsJsonAsync($"/api/users/{id}/password", new { password = TemporaryPassword })
        };
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        // The access token hasn't expired, but it is signed out on its next request, for reads and writes alike.
        Assert.Equal(HttpStatusCode.Unauthorized, (await mobile.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await mobile.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await mobile.PostAsJsonAsync("/api/projects", new { name = "Payments" })).StatusCode);
        // The admin's own session is untouched.
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/projects")).StatusCode);
    }

    [Fact]
    public async Task Enabling_an_account_again_keeps_its_old_bearer_token_signed_out_and_leaves_other_tokens_working()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        var adminRequest = TestAuth.ValidAdmin();
        using var admin = await TestAuth.SignedInAdminAsync(factory, adminRequest);
        var (id, _) = await CreatePriyaAsync(factory, admin);
        using var mobile = TestAuth.CreateClient(factory);
        mobile.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(mobile, "priya", TestAuth.ChangedPassword));
        using var adminMobile = TestAuth.CreateClient(factory);
        adminMobile.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(adminMobile, adminRequest.Username!, adminRequest.Password!));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{id}/disabled", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{id}/disabled", new { disabled = false })).StatusCode);

        // The token from before the disable stays signed out; signing in again gives a token that works.
        Assert.Equal(HttpStatusCode.Unauthorized, (await mobile.GetAsync("/api/auth/me")).StatusCode);
        mobile.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(mobile, "priya", TestAuth.ChangedPassword));
        Assert.Equal(HttpStatusCode.OK, (await mobile.GetAsync("/api/projects")).StatusCode);
        // Another account's bearer token is untouched.
        Assert.Equal(HttpStatusCode.OK, (await adminMobile.GetAsync("/api/projects")).StatusCode);
    }

    private static async Task<string> AccessTokenAsync(HttpClient client, string identifier, string password)
    {
        var token = await client.PostAsJsonAsync("/api/auth/token", new { identifier, password });
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        return (await token.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
    }

    [Fact]
    public async Task SuperAdmin_with_a_pending_password_change_cannot_create_accounts()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        var admin = TestAuth.ValidAdmin();
        await TestAuth.InitializeAsync(factory, admin, pendingPasswordChange: true);
        using var client = TestAuth.CreateClient(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login",
            new { identifier = admin.Username, password = admin.Password })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/users", NewUser())).StatusCode);
    }
}
