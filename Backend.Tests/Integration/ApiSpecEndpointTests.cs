using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Domain.Enums;
using Backend.Features.ApiSpecs;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Tests.Integration;

[Collection(PostgreSqlCollection.Name)]
public sealed class ApiSpecEndpointTests(PostgreSqlFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private const string Spec = """
        openapi: 3.0.3
        info: {title: Payments, version: "1.0"}
        security: [{bearerAuth: []}]
        components:
          securitySchemes:
            bearerAuth: {type: http, scheme: bearer}
          schemas:
            PaymentCreate: {type: object}
        paths:
          /payments:
            get:
              operationId: listPayments
              tags: [payments]
              responses: {"200": {description: ok}, "401": {description: no}}
            post:
              operationId: createPayment
              requestBody: {content: {application/json: {schema: {$ref: "#/components/schemas/PaymentCreate"}}}}
              responses: {"201": {description: ok}}
          /payouts:
            post:
              operationId: createPayout
              responses: {"201": {description: ok}}
          /health:
            get:
              security: []
              responses: {"200": {description: ok}}
        """;

    [Fact]
    public async Task Import_then_get_lists_endpoints_with_security_and_request_body()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec",
            new { source = "FileUpload", content = Spec, filename = "../payments.yaml" });
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var report = await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json);
        Assert.Equal("payments.yaml", report!.Filename);
        Assert.Equal("3.0.3", report.OpenApiVersion);
        Assert.Equal(4, report.OperationCount);

        var spec = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        Assert.Null(spec!.Changes);
        Assert.Equal("bearerAuth", Assert.Single(spec.SecuritySchemes, s => s.Global).Name);
        var create = Assert.Single(spec.Endpoints, e => e.OperationId == "createPayment");
        Assert.Equal("PaymentCreate", create.RequestBody);
        Assert.Equal(["bearerAuth"], create.Security);
        Assert.Empty(Assert.Single(spec.Endpoints, e => e.Path == "/health").Security);
        Assert.Equal(["200", "401"], Assert.Single(spec.Endpoints, e => e.OperationId == "listPayments").Responses);

        var document = await client.GetAsync($"/api/projects/{projectId}/spec/document");
        Assert.Equal("text/plain", document.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Spec, await document.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Import_rejects_unresolved_refs_and_undeclared_path_parameters_and_warns_on_oauth2()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new
        {
            source = "Paste",
            content = """
                {"openapi": "3.0.3", "info": {"title": "t", "version": "1"},
                 "components": {"securitySchemes": {"oauth2": {"type": "oauth2", "flows": {"clientCredentials": {"tokenUrl": "https://x.test/t", "scopes": {}}}}}},
                 "paths": {
                   "/refunds": {"post": {"requestBody": {"content": {"application/json": {"schema": {"$ref": "#/components/schemas/RefundRequest"}}}}, "responses": {"201": {"description": "ok"}}}},
                   "/payments/{id}": {"get": {"responses": {"200": {"description": "ok"}}}}}}
                """
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync<ImportSpec.Report>(Json);
        Assert.Contains(report!.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("RefundRequest\" could not be resolved"));
        Assert.Contains(report.Issues, i => i is { Severity: IssueSeverity.Error, Location: "paths./payments/{id}.get.parameters" });
        Assert.Contains(report.Issues, i => i is { Severity: IssueSeverity.Warning, Location: "components.securitySchemes.oauth2" });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/projects/{projectId}/spec")).StatusCode);
    }

    [Fact]
    public async Task Import_skips_path_extensions_that_would_point_at_another_host()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new
        {
            source = "Paste",
            content = """
                {"openapi": "3.1.0", "info": {"title": "t", "version": "1"},
                 "paths": {
                   "/me": {"get": {"responses": {"200": {"description": "ok"}}}},
                   "x-@evil.test/me": {"get": {"responses": {"200": {"description": "ok"}}}}}}
                """
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.OperationCount);
        var spec = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        Assert.Equal("/me", Assert.Single(spec!.Endpoints).Path);
    }

    // The YAML reader recurses once per level, so deep nesting would end the process with a stack overflow, and it copies
    // every alias, so nested ones would take gigabytes. Both are refused before parsing; a few aliases still import.
    [Fact]
    public async Task Import_refuses_yaml_nested_too_deep_or_expanding_too_far()
    {
        async Task<(ParsedSpec?, List<SpecIssue>)> Read(string extra) => await SpecDocument.ReadAsync(Spec + "\n" + extra, CancellationToken.None);

        var (deep, deepIssues) = await Read("x-deep:\n  " + string.Concat(Enumerable.Repeat("- ", 5000)) + "x\n");
        Assert.Null(deep);
        Assert.Equal(new SpecIssue(IssueSeverity.Error, "document", "The document is nested more than 64 levels deep."), Assert.Single(deepIssues));

        var (expanded, expandedIssues) = await Read("x-a0: &a0 [lol]\n" + string.Concat(Enumerable.Range(1, 7)
            .Select(i => $"x-a{i}: &a{i} [{string.Join(",", Enumerable.Repeat($"*a{i - 1}", 10))}]\n")));
        Assert.Null(expanded);
        Assert.Equal(new SpecIssue(IssueSeverity.Error, "document", "The document has more than 1,000,000 nodes once its YAML aliases are expanded."),
            Assert.Single(expandedIssues));

        // An alias before its anchor ends would go uncounted, so it is refused: here a reversed chain of the same size.
        var (reversed, reversedIssues) = await Read(string.Concat(Enumerable.Range(0, 7)
            .Select(i => $"x-a{i}: &a{i} [{string.Join(",", Enumerable.Repeat($"*a{i + 1}", 10))}]\n")) + "x-a7: &a7 [lol]\n");
        Assert.Null(reversed);
        Assert.Equal(new SpecIssue(IssueSeverity.Error, "document", "The YAML alias *a1 is used before its anchor's node ends."),
            Assert.Single(reversedIssues));

        var (reused, _) = await Read("x-a0: &a0 {description: shared}\nx-a1: *a0\n");
        Assert.NotNull(reused);
    }

    [Fact]
    public async Task Import_reports_unparseable_document()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = "not: [valid" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync<ImportSpec.Report>(Json);
        Assert.Equal(IssueSeverity.Error, Assert.Single(report!.Issues).Severity);
    }

    [Fact]
    public async Task Reimport_keeps_testing_choices_and_reports_changes()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Spec })).EnsureSuccessStatusCode();
        var first = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        var payout = Assert.Single(first!.Endpoints, e => e.Path == "/payouts");

        var patch = await client.PatchAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{payout.Id}", new { testing = "NeverTest" });
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        (await client.PostAsync($"/api/projects/{projectId}/scenarios/generate", null)).EnsureSuccessStatusCode();

        var changed = Spec
            .Replace("""responses: {"201": {description: ok}}""" + "\n  /payouts", """responses: {"201": {description: ok}, "409": {description: dup}}""" + "\n  /payouts")
            .Replace("  /health:\n    get:\n      security: []\n      responses: {\"200\": {description: ok}}", "  /refunds:\n    post:\n      responses: {\"201\": {description: ok}}");
        Assert.NotEqual(Spec, changed);
        var reimport = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = changed });
        Assert.Equal(HttpStatusCode.Created, reimport.StatusCode);
        var report = await reimport.Content.ReadFromJsonAsync<ImportSpec.Report>(Json);

        var second = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        // Scenarios were re-synced onto the new spec, including the new endpoint, without a separate generate.
        Assert.True(Assert.Single(second!.Endpoints, e => e.Path == "/refunds").ScenarioCount > 0);
        Assert.Equal(report!.Scenarios, second.Endpoints.Sum(e => e.ScenarioCount));
        Assert.Equal(EndpointTesting.NeverTest, Assert.Single(second!.Endpoints, e => e.Path == "/payouts").Testing);
        Assert.Equal("New", Assert.Single(second.Endpoints, e => e.Path == "/refunds").Change);
        Assert.Equal("Modified", Assert.Single(second.Endpoints, e => e.OperationId == "createPayment").Change);
        Assert.Null(Assert.Single(second.Endpoints, e => e.OperationId == "listPayments").Change);
        Assert.Equal((1, 1), (second.Changes!.Added, second.Changes.Modified));
        Assert.Equal(["GET /health"], second.Changes.Removed);
    }

    [Fact]
    public async Task Bulk_testing_change_applies_to_every_listed_endpoint_or_none()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Spec })).EnsureSuccessStatusCode();
        var url = $"/api/projects/{projectId}/spec/endpoints";
        async Task<List<GetSpec.EndpointRow>> Endpoints() =>
            (await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints;
        var posts = (await Endpoints()).Where(e => e.HttpMethod == "POST").Select(e => e.Id).ToArray();
        Assert.Equal(2, posts.Length);

        var stale = await client.PatchAsJsonAsync(url, new { endpointIds = posts.Append(Guid.NewGuid()), testing = "NeverTest" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PatchAsJsonAsync($"{url}/{Guid.NewGuid()}", new { testing = "NeverTest" })).StatusCode);
        Assert.All(await Endpoints(), e => Assert.Equal(EndpointTesting.Included, e.Testing));

        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PatchAsJsonAsync(url, new { endpointIds = Array.Empty<Guid>(), testing = "NeverTest" })).StatusCode);
        // The enum converter accepts numbers; one outside EndpointTesting must not be stored.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PatchAsJsonAsync(url, new { endpointIds = posts, testing = 7 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PatchAsJsonAsync($"{url}/{posts[0]}", new { testing = 7 })).StatusCode);
        Assert.All(await Endpoints(), e => Assert.Equal(EndpointTesting.Included, e.Testing));

        var bulk = await client.PatchAsJsonAsync(url, new { endpointIds = posts, testing = "NeverTest" });
        Assert.Equal(HttpStatusCode.NoContent, bulk.StatusCode);
        Assert.All(await Endpoints(), e =>
            Assert.Equal(e.HttpMethod == "POST" ? EndpointTesting.NeverTest : EndpointTesting.Included, e.Testing));
    }

    private const string Fleet = """
        openapi: 3.0.3
        info: {title: Fleet, version: "1.0"}
        components:
          schemas:
            Vehicle: {type: object, required: [plate], properties: {plate: {type: string}}}
        paths:
          /vehicles:
            post:
              parameters: [{name: Idempotency-Key, in: header, required: true, schema: {type: string}}]
              requestBody: {required: true, content: {application/json: {schema: {$ref: "#/components/schemas/Vehicle"}}}}
              responses: {"201": {description: ok}}
          /vehicles/{vehicle_id}:
            get:
              parameters: [{name: vehicle_id, in: path, required: true, schema: {type: string}}]
              responses: {"200": {description: ok}}
          /health:
            get:
              responses: {"200": {description: ok}}
        """;

    [Fact]
    public async Task Import_warns_about_endpoints_that_cant_be_filled_and_saved_test_values_fill_them()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Fleet });
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var warnings = (await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues;
        // The Idempotency-Key header needs no example: the runner sends its own key.
        Assert.Equal(["paths./vehicles.post", "paths./vehicles/{vehicle_id}.get"], warnings.Select(w => w.Location).Order());
        Assert.All(warnings, w => Assert.Equal(IssueSeverity.Warning, w.Severity));
        Assert.Contains("path parameter \"vehicle_id\"", Assert.Single(warnings, w => w.Location.EndsWith(".get")).Message);
        Assert.Contains("request body", Assert.Single(warnings, w => w.Location.EndsWith(".post")).Message);

        var spec = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        var get = Assert.Single(spec!.Endpoints, e => e.Path == "/vehicles/{vehicle_id}");
        var post = Assert.Single(spec.Endpoints, e => e.Path == "/vehicles");
        Assert.Equal(["path parameter \"vehicle_id\""], get.Missing);
        Assert.Equal("path:vehicle_id", Assert.Single(get.Inputs).Key);
        Assert.True(Assert.Single(post.Inputs).Generated);
        Assert.Equal("application/json", post.Body!.ContentType);
        Assert.NotNull(spec.Schemas?.GetProperty("Vehicle"));

        string Url(GetSpec.EndpointRow row) => $"/api/projects/{projectId}/spec/endpoints/{row.Id}/test-values";
        async Task<HttpStatusCode> Save(GetSpec.EndpointRow row, object values) => (await client.PutAsJsonAsync(Url(row), values)).StatusCode;
        // Only declared required parameters, a JSON object or array body on an endpoint with one, within the limits.
        Assert.Equal(HttpStatusCode.BadRequest, await Save(get, new { parameters = new Dictionary<string, string> { ["query:other"] = "1" } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(post, new { parameters = new Dictionary<string, string> { ["header:Idempotency-Key"] = "k" } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(get, new { body = new { plate = "x" } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(post, new { body = "plate" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(post, new { body = new { plate = new string('x', SaveTestValues.MaxBodyBytes) } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(get,
            new { parameters = new Dictionary<string, string> { ["path:vehicle_id"] = new string('x', SaveTestValues.MaxValueLength + 1) } }));

        Assert.Equal(HttpStatusCode.NoContent, await Save(get, new { parameters = new Dictionary<string, string> { ["path:vehicle_id"] = "v-1" } }));
        Assert.Equal(HttpStatusCode.NoContent, await Save(post, new { body = new { plate = "ABC-123" } }));
        spec = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        Assert.All(spec!.Endpoints, e => Assert.Empty(e.Missing));
        Assert.Equal("v-1", Assert.Single(spec.Endpoints, e => e.Path == "/vehicles/{vehicle_id}")
            .Saved!.Value.GetProperty("parameters").GetProperty("path:vehicle_id").GetString());

        // A re-import carries the values over to the same path and method, so the new spec imports without warnings.
        var reimport = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec",
            new { source = "Paste", content = Fleet.Replace("title: Fleet", "title: Fleet 2") });
        Assert.Equal(HttpStatusCode.Created, reimport.StatusCode);
        Assert.Empty((await reimport.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues);
        spec = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        Assert.Equal("ABC-123", Assert.Single(spec!.Endpoints, e => e.Path == "/vehicles")
            .Saved!.Value.GetProperty("body").GetProperty("plate").GetString());

        // Saving nothing clears them.
        Assert.Equal(HttpStatusCode.NoContent, await Save(Assert.Single(spec.Endpoints, e => e.Path == "/vehicles"), new { }));
        spec = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        var cleared = Assert.Single(spec!.Endpoints, e => e.Path == "/vehicles");
        Assert.Null(cleared.Saved);
        Assert.Equal(["request body"], cleared.Missing);
    }

    [Fact]
    public async Task An_optional_query_parameter_can_be_saved_and_is_never_missing()
    {
        const string content = """
            openapi: 3.0.3
            info: {title: Pets, version: "1.0"}
            paths:
              /pets:
                get:
                  parameters:
                    - {name: status, in: query, schema: {type: string, enum: [available, sold]}}
                    - {name: limit, in: query, required: true, schema: {type: integer, default: 10}}
                    - {name: X-Trace, in: header, schema: {type: string}}
                    - {name: session, in: cookie, schema: {type: string}}
                  responses: {"200": {description: ok}}
            """;
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content });
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        Assert.Empty((await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues);
        async Task<GetSpec.EndpointRow> Row() =>
            Assert.Single((await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints);

        var row = await Row();
        Assert.Equal([new("query:status", "query", "status", "available", false, false), new("query:limit", "query", "limit", "10", false, true)], row.Inputs);
        Assert.Empty(row.Missing);

        async Task<HttpStatusCode> Save(string key, string value) => (await client.PutAsJsonAsync(
            $"/api/projects/{projectId}/spec/endpoints/{row.Id}/test-values",
            new { parameters = new Dictionary<string, string> { [key] = value } })).StatusCode;
        Assert.Equal(HttpStatusCode.BadRequest, await Save("header:X-Trace", "t"));
        Assert.Equal(HttpStatusCode.BadRequest, await Save("cookie:session", "s"));
        Assert.Equal(HttpStatusCode.NoContent, await Save("query:status", "sold"));
        Assert.Equal("sold", (await Row()).Saved!.Value.GetProperty("parameters").GetProperty("query:status").GetString());
        // An emptied field removes the value.
        Assert.Equal(HttpStatusCode.NoContent, await Save("query:status", ""));
        Assert.Null((await Row()).Saved);
    }

    // Laid out as FastAPI writes Path(examples=[7]), Field(examples=["keyboard"]) and Body(examples=[...]).
    internal const string FastApi = """
        openapi: 3.1.0
        info: {title: FastAPI, version: "1.0"}
        security: [{bearerAuth: []}]
        components:
          securitySchemes: {bearerAuth: {type: http, scheme: bearer}}
          schemas:
            Order: {type: object, required: [item, quantity], properties: {item: {type: string, title: Item, examples: [keyboard]}, quantity: {type: integer, examples: [2]}, note: {type: string, examples: [fragile]}}}
            Note: {type: object, required: [text], properties: {text: {type: string}}}
        paths:
          /orders/{order_id}:
            put:
              parameters: [{name: order_id, in: path, required: true, schema: {type: integer, examples: [7], title: Order Id}}]
              requestBody: {required: true, content: {application/json: {schema: {$ref: "#/components/schemas/Order"}}}}
              responses: {"200": {description: ok}}
          /notes:
            post:
              requestBody: {required: true, content: {application/json: {schema: {$ref: "#/components/schemas/Note", examples: [{text: hello}]}}}}
              responses: {"200": {description: ok}}
        """;

    [Fact]
    public async Task A_spec_with_FastAPI_examples_imports_without_warnings()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = FastApi });
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        Assert.Empty((await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues);

        var endpoints = (await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints;
        Assert.All(endpoints, endpoint => Assert.Empty(endpoint.Missing));
        Assert.All(endpoints, endpoint => Assert.True(endpoint.Body!.HasExample));
        Assert.Equal("7", Assert.Single(endpoints.Single(endpoint => endpoint.Path == "/orders/{order_id}").Inputs).Example);
    }

    [Fact]
    public async Task A_required_body_that_cant_be_sent_is_reported_as_unsendable_not_as_a_missing_value()
    {
        const string upload = """
            openapi: 3.0.3
            info: {title: Upload, version: "1.0"}
            paths:
              /files/{id}:
                post:
                  parameters: [{name: id, in: path, required: true, schema: {type: string}}]
                  requestBody: {required: true, content: {multipart/form-data: {schema: {type: object, required: [file], properties: {file: {type: string, format: binary}}}}}}
                  responses: {"201": {description: ok}}
            """;
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = upload });
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var warnings = (await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues.Select(w => w.Message).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, m => m.Contains("path parameter \"id\"") && m.Contains("Enter test values"));
        Assert.Contains(warnings, m => m.EndsWith(TestValues.UnsendableBody) && !m.Contains("Enter test values"));

        var endpoint = Assert.Single((await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints);
        Assert.Null(endpoint.Body);
        // The unsendable body comes first, so the runner reports it rather than the value the user could enter.
        Assert.Equal([TestValues.UnsendableBodyLabel, "path parameter \"id\""], endpoint.Missing);
        Assert.Equal(TestValues.UnsendableBody, TestValues.RunnerMessage(endpoint.Missing[0]));
    }

    [Fact]
    public async Task A_swagger_2_form_is_required_when_one_of_its_fields_is()
    {
        const string swagger = """
            swagger: "2.0"
            info: {title: Forms, version: "1.0"}
            parameters:
              Shared: {name: code, in: formData, type: string, required: true}
            paths:
              /login:
                post:
                  consumes: [application/x-www-form-urlencoded]
                  parameters: [{name: username, in: formData, type: string, required: true}]
                  responses: {"200": {description: ok}}
              /shared:
                post:
                  consumes: [application/x-www-form-urlencoded]
                  parameters: [{$ref: "#/parameters/Shared"}]
                  responses: {"200": {description: ok}}
              /upload:
                post:
                  consumes: [multipart/form-data]
                  parameters: [{name: file, in: formData, type: file, required: true}]
                  responses: {"200": {description: ok}}
              /optional:
                post:
                  consumes: [multipart/form-data]
                  parameters: [{name: file, in: formData, type: file}, {name: note, in: formData, type: string}]
                  responses: {"200": {description: ok}}
              /json:
                post:
                  consumes: [application/json]
                  parameters: [{name: body, in: body, schema: {type: object, required: [name], properties: {name: {type: string}}}}]
                  responses: {"200": {description: ok}}
            """;
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = swagger });
        var warnings = (await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues.Select(w => w.Message).ToList();
        Assert.Contains(warnings, m => m.StartsWith("POST /login can't be run yet"));
        Assert.Contains(warnings, m => m.StartsWith("POST /upload can't be run: "));

        var missing = (await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints
            .ToDictionary(e => e.Path, e => string.Join(", ", e.Missing));
        Assert.Equal(TestValues.BodyLabel, missing["/login"]);
        Assert.Equal(TestValues.BodyLabel, missing["/shared"]);
        Assert.Equal(TestValues.UnsendableBodyLabel, missing["/upload"]);
        // Nothing in the form is required, and a JSON body says itself whether it is.
        Assert.Equal("", missing["/optional"]);
        Assert.Equal("", missing["/json"]);
    }

    [Fact]
    public async Task Import_warns_when_an_unquoted_example_lost_digits_the_field_needs()
    {
        const string phones = """
            openapi: 3.0.3
            info: {title: Phones, version: "1.0"}
            paths:
              /phones:
                post:
                  requestBody:
                    required: true
                    content:
                      application/json:
                        schema:
                          type: object
                          required: [phone, zip, count]
                          properties:
                            phone: {type: string, example: 0917}
                            zip: {type: string, example: 6004}
                            count: {type: integer, example: 02}
                  responses: {"200": {description: ok}}
            """;
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        var import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = phones });
        // 6004 is the same as text, and a number field loses nothing.
        var warning = Assert.Single((await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues);
        Assert.Equal("paths./phones.post", warning.Location);
        Assert.StartsWith("POST /phones sends \"917\" where the spec has 0917.", warning.Message);

        // The same for a const, which only OpenAPI 3.1 has.
        projectId = await CreateProjectAsync(client);
        import = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new
        {
            source = "Paste",
            content = phones.Replace("3.0.3", "3.1.0").Replace("example: 0917", "const: 0917")
        });
        warning = Assert.Single((await import.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues);
        Assert.StartsWith("POST /phones sends \"917\" where the spec has 0917.", warning.Message);
    }

    [Fact]
    public async Task Form_bodies_take_test_values_unless_a_file_is_required()
    {
        const string forms = """
            openapi: 3.1.0
            info: {title: Forms, version: "1.0"}
            components:
              schemas:
                Upload: {type: object, required: [file], properties: {file: {type: string, contentMediaType: application/octet-stream}}}
                UploadAlias: {$ref: "#/components/schemas/Upload"}
                Optional: {type: object, properties: {file: {type: string, format: binary}}}
                Loop: {allOf: [{$ref: "#/components/schemas/Loop"}, {$ref: "#/components/schemas/Loop"}], anyOf: [{$ref: "#/components/schemas/Loop"}, {type: object}]}
            paths:
              /login:
                post:
                  requestBody: {required: true, content: {application/x-www-form-urlencoded: {schema: {type: object, required: [username], properties: {username: {type: string}}}}}}
                  responses: {"200": {description: ok}}
              /both:
                post:
                  requestBody: {required: true, content: {application/x-www-form-urlencoded: {example: {a: 1}}, application/json: {example: {a: 1}}}}
                  responses: {"200": {description: ok}}
              /avatar:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {type: object, required: [name], properties: {name: {type: string}, photo: {type: string, contentMediaType: image/png}}}}}}
                  responses: {"200": {description: ok}}
              /text-example:
                post:
                  requestBody: {required: true, content: {application/x-www-form-urlencoded: {example: "a=1"}}}
                  responses: {"200": {description: ok}}
              /upload:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {$ref: "#/components/schemas/Upload"}}}}
                  responses: {"200": {description: ok}}
              /uploads:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {allOf: [{type: object, required: [files], properties: {files: {type: array, items: {type: string, format: binary}}}}]}}}}
                  responses: {"200": {description: ok}}
              /upload-either-form:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {$ref: "#/components/schemas/Upload"}}, application/x-www-form-urlencoded: {schema: {$ref: "#/components/schemas/Upload"}}}}
                  responses: {"200": {description: ok}}
              /upload-required-in-another-part:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {allOf: [{$ref: "#/components/schemas/Optional"}, {required: [file]}]}}}}
                  responses: {"200": {description: ok}}
              /upload-required-beside-parts:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {type: object, required: [file], allOf: [{$ref: "#/components/schemas/Optional"}]}}}}
                  responses: {"200": {description: ok}}
              /upload-behind-an-alias:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {allOf: [{$ref: "#/components/schemas/UploadAlias"}, {type: object, required: [name], properties: {name: {type: string, examples: [cv]}}}]}}}}
                  responses: {"200": {description: ok}}
              /upload-in-every-option:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {oneOf: [{$ref: "#/components/schemas/Upload"}, {type: object, required: [scan], properties: {scan: {type: string, format: binary}}}]}}}}
                  responses: {"200": {description: ok}}
              /upload-required-beside-options:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {type: object, properties: {file: {type: string, format: binary}}, anyOf: [{required: [file]}]}}}}
                  responses: {"200": {description: ok}}
              /file-or-url:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {oneOf: [{$ref: "#/components/schemas/Upload"}, {type: object, required: [url], properties: {url: {type: string}}}]}}}}
                  responses: {"200": {description: ok}}
              /optional-part:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {allOf: [{$ref: "#/components/schemas/Optional"}]}}}}
                  responses: {"200": {description: ok}}
              /text:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {type: object, required: [note], properties: {note: {type: string, contentMediaType: text/plain}}}}}}
                  responses: {"200": {description: ok}}
              /loop:
                post:
                  requestBody: {required: true, content: {multipart/form-data: {schema: {$ref: "#/components/schemas/Loop"}}}}
                  responses: {"200": {description: ok}}
            """;
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = forms })).EnsureSuccessStatusCode();
        var endpoints = (await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints
            .ToDictionary(e => e.Path);

        Assert.Equal((FormBody.UrlEncoded, false), (endpoints["/login"].Body!.ContentType, endpoints["/login"].Body!.HasExample));
        Assert.Equal([TestValues.BodyLabel], endpoints["/login"].Missing);
        // JSON is preferred, as before, and an optional file doesn't stop a multipart form.
        Assert.Equal("application/json", endpoints["/both"].Body!.ContentType);
        Assert.Equal(FormBody.Multipart, endpoints["/avatar"].Body!.ContentType);
        // An example that isn't an object of fields can't be encoded.
        Assert.False(endpoints["/text-example"].Body!.HasExample);
        Assert.Equal([TestValues.BodyLabel], endpoints["/text-example"].Missing);
        // A required file is found whichever form type, allOf part or option asks for it.
        Assert.All(endpoints.Values.Where(e => e.Path.StartsWith("/upload")), e => Assert.Equal((e.Path, TestValues.UnsendableBodyLabel), (e.Path, Assert.Single(e.Missing))));
        Assert.All(new[] { "/file-or-url", "/optional-part", "/text", "/loop" }, path => Assert.Equal((path, TestValues.BodyLabel), (path, Assert.Single(endpoints[path].Missing))));

        async Task<HttpStatusCode> Save(object body) =>
            (await client.PutAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{endpoints["/login"].Id}/test-values", new { body })).StatusCode;
        Assert.Equal(HttpStatusCode.BadRequest, await Save(new[] { 1 }));
        Assert.Equal(HttpStatusCode.NoContent, await Save(new { username = "ana" }));
        var saved = (await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!;
        Assert.Empty(saved.Endpoints.Single(e => e.Path == "/login").Missing);
    }

    [Fact]
    public async Task Reimporting_the_same_document_changes_nothing()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Spec })).EnsureSuccessStatusCode();
        var first = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);

        var again = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Spec });

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(4, (await again.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.OperationCount);
        var second = await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json);
        Assert.Equal(first!.Id, second!.Id);
        Assert.Null(second.Changes);
    }

    [Fact]
    public async Task Url_import_refuses_link_local_metadata_address()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/spec",
            new { source = "Url", url = "http://169.254.169.254/latest/meta-data/openapi.yaml" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("url", (await response.Content.ReadFromJsonAsync<ImportSpec.Report>(Json))!.Issues.Single().Location);
    }

    [Theory]
    [InlineData("169.254.169.254", true)]
    [InlineData("::ffff:169.254.169.254", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00:ec2::254", true)]
    [InlineData("100.100.100.200", true)]
    [InlineData("64:ff9b::a9fe:a9fe", true)]
    [InlineData("64:ff9b::a00:5", false)]
    [InlineData("fd00::1", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("127.0.0.1", false)]
    public void Fetch_blocks_link_local_and_unspecified_addresses(string address, bool blocked) =>
        Assert.Equal(blocked, ImportSpec.IsBlocked(IPAddress.Parse(address)));

    // A proxy would receive the request instead, so the connect-time address check would never see the target.
    [Fact]
    public void Fetch_ignores_proxy_environment() => Assert.False(ImportSpec.CreateFetchHandler().UseProxy);

    [Fact]
    public async Task Viewers_cannot_import_or_change_testing()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());
        var projectId = await CreateProjectAsync(client);
        (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Spec })).EnsureSuccessStatusCode();
        var endpoint = (await client.GetFromJsonAsync<GetSpec.Response>($"/api/projects/{projectId}/spec", Json))!.Endpoints[0];

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.ProjectMembers.Where(m => m.ProjectId == projectId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Role, ProjectRole.Viewer));
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync($"/api/projects/{projectId}/spec", new { source = "Paste", content = Spec })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PatchAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{endpoint.Id}", new { testing = "NeverTest" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PatchAsJsonAsync($"/api/projects/{projectId}/spec/endpoints", new { endpointIds = new[] { endpoint.Id }, testing = "NeverTest" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync($"/api/projects/{projectId}/spec/endpoints/{endpoint.Id}/test-values", new { })).StatusCode);
        // Reads stay open to viewers.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/projects/{projectId}/spec")).StatusCode);
    }

    [Fact]
    public async Task Spec_endpoints_hide_projects_from_non_members()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var factory = new BackendFactory(database);
        using var client = await TestAuth.SignedInAdminAsync(factory, TestAuth.ValidAdmin());

        var response = await client.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/spec", new { source = "Paste", content = Spec });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<Guid> CreateProjectAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/projects", new { name = "Payments" });
        return (await response.Content.ReadFromJsonAsync<ProjectResponse>())!.Id;
    }
}
