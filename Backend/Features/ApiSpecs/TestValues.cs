using System.Text.Json;
using Backend.Features.TestRuns;

namespace Backend.Features.ApiSpecs;

// What the runner sends for an endpoint's required path, query and header parameters and its JSON or form body: the value an
// owner or editor saved (ApiEndpoint.TestValues), then the spec's example, const, default or enum value (PROJECT.md 26).
// An optional query parameter is sent only when a value is saved for it.
// Shared by the runner, the import warnings and the spec page, so the three can't drift apart.
// Saved shape: { "parameters": { "path:vehicle_id": "42", "header:X-Tenant": "a" }, "body": { ... } }. A form body is saved
// as a JSON object of its fields (FormBody).
public static class TestValues
{
    public const string Hint = "Enter it under Test values on the endpoint list.";

    // in: path, query or header. Generated: the runner fills it on every request, so it needs no value.
    // Required is false only for an optional query parameter.
    public sealed record Input(string Key, string In, string Name, string? Example, bool Generated, bool Required);

    // Schema is the media type's schema, with the requestBody $ref resolved; component $refs inside stay as they are.
    public sealed record BodyInput(string ContentType, JsonElement? Schema, bool Required, bool HasExample);

    // Missing holds labels such as path parameter "id" or request body. Inputs and BodyInput are what Inputs returned. AsText
    // holds the numbers and booleans in the spec's examples that are sent as text, because their schema only allows that,
    // and the text consts, which are stored as text even when the spec has a number.
    public sealed record Filled(List<(Input Input, string Value)> Parameters, string? ContentType, JsonElement? Body, List<string> Missing,
        List<Input> Inputs, BodyInput? BodyInput, List<string> AsText);

    public const string BodyLabel = "request body";

    // A required body that is neither JSON nor a form without files: the runner can't send it, and no test value fixes that.
    public const string UnsendableBodyLabel = "request body (unsupported type)";
    public const string UnsendableBody = "The request body is required, but ChaosLab can't send it: it sends JSON and form fields, not files or other formats.";

    public static string Key(string location, string name) => $"{location}:{name}";

    // The path, query and required header parameters, and the body if the runner can send it: JSON, else a form.
    // bodyRequired is true also for a required body it can't send, which can't be filled. asText gets, by input key, what
    // Filled.AsText holds.
    public static (List<Input> Parameters, BodyInput? Body, bool BodyRequired) Inputs(
        JsonElement root, JsonElement parameters, JsonElement? requestBody, Dictionary<string, List<string>>? asText = null)
    {
        var inputs = new List<Input>();
        if (parameters.ValueKind == JsonValueKind.Array)
            foreach (var raw in parameters.EnumerateArray())
            {
                if (Deref(root, raw) is not { ValueKind: JsonValueKind.Object } parameter)
                    continue;
                var name = Text(parameter, "name");
                var location = Text(parameter, "in");
                var required = location == "path"
                    || (parameter.TryGetProperty("required", out var flag) && flag.ValueKind == JsonValueKind.True);
                // shortcut: optional headers and cookie parameters are never sent; add them when scenarios need them.
                if (name is null || location is not ("path" or "query" or "header") || (!required && location != "query"))
                    continue;
                var numbers = new List<string>();
                var example = Example(root, parameter, numbers) is { ValueKind: JsonValueKind.String or JsonValueKind.Number
                    or JsonValueKind.True or JsonValueKind.False } value
                    ? value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText()
                    : null;
                var generated = location == "header" && RunExecutor.IsIdempotencyHeader(name);
                inputs.Add(new(Key(location, name), location, name, example, generated, required));
                asText?.TryAdd(Key(location, name), numbers);
            }

        if (requestBody is not { } document || Deref(root, document) is not { ValueKind: JsonValueKind.Object } body)
            return (inputs, null, false);
        var bodyRequired = body.TryGetProperty("required", out var bodyFlag) && bodyFlag.ValueKind == JsonValueKind.True;
        var media = body.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object
            ? content.EnumerateObject().Where(type => type.Value.ValueKind == JsonValueKind.Object)
                .Select(type => (Type: (JsonProperty?)type, Rank: type.Name.Contains("json", StringComparison.OrdinalIgnoreCase) ? 0
                    : !FormBody.IsForm(type.Name) || FormBody.NeedsFile(root, type.Value) ? 3
                    : FormBody.Is(type.Name, FormBody.UrlEncoded) ? 1 : 2))
                .Where(type => type.Rank < 3).OrderBy(type => type.Rank).Select(type => type.Type).FirstOrDefault()
            : null;
        if (media is not { } chosen)
            return (inputs, null, bodyRequired);
        return (inputs, new BodyInput(chosen.Name, chosen.Value.TryGetProperty("schema", out var schema) ? schema : null, bodyRequired,
            BodyExample(root, chosen.Name, chosen.Value) is not null), bodyRequired);
    }

    // The values to send. A body is sent when one is saved or the spec has an example, even if it is optional.
    public static Filled Fill(JsonElement root, JsonElement parameters, JsonElement? requestBody, JsonElement? saved)
    {
        var numbers = new Dictionary<string, List<string>>();
        var (inputs, bodyInput, bodyRequired) = Inputs(root, parameters, requestBody, numbers);
        var asText = new List<string>();
        var savedParameters = saved is { ValueKind: JsonValueKind.Object } values
            && values.TryGetProperty("parameters", out var list) && list.ValueKind == JsonValueKind.Object ? list : default;
        var filled = new List<(Input, string)>();
        var missing = new List<string>();
        foreach (var input in inputs)
        {
            var isSaved = savedParameters.ValueKind == JsonValueKind.Object && savedParameters.TryGetProperty(input.Key, out var own)
                && own.ValueKind == JsonValueKind.String;
            var value = isSaved ? savedParameters.GetProperty(input.Key).GetString() : input.Required ? input.Example : null;
            if (!isSaved && value is not null)
                asText.AddRange(numbers[input.Key]);
            // Not even the spec's example is sent for it, so a run only changes when someone saves a value.
            if (value is null && !input.Required)
                continue;
            // The runner replaces it on every request (RunExecutor.Prepared.Create), so a placeholder is enough.
            if (value is null && input.Generated)
                value = "";
            if (value is null)
                missing.Add($"{input.In} parameter \"{input.Name}\"");
            else
                filled.Add((input, value));
        }

        JsonElement? body = saved is { ValueKind: JsonValueKind.Object } withBody && withBody.TryGetProperty("body", out var savedBody)
            && savedBody.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? savedBody : null;
        // A re-import can turn a JSON body into a form, and a saved array is no form.
        if (bodyInput is not null && !Fits(bodyInput.ContentType, body))
            body = null;
        if (bodyInput is not null)
            body ??= Deref(root, requestBody!.Value) is { } resolved && resolved.TryGetProperty("content", out var content)
                && content.TryGetProperty(bodyInput.ContentType, out var media) ? BodyExample(root, bodyInput.ContentType, media, asText) : null;
        else
            body = null;
        // The unsendable body goes first, so the runner reports it rather than a value the user could enter.
        if (body is null && bodyRequired && bodyInput is null)
            missing.Insert(0, UnsendableBodyLabel);
        else if (body is null && bodyRequired)
            missing.Add(BodyLabel);
        return new(filled, body is null ? null : bodyInput!.ContentType, body, missing, inputs, bodyInput, asText);
    }

    // Why the runner could not build the request, for one missing label from Fill.
    public static string RunnerMessage(string missing) => missing switch
    {
        UnsendableBodyLabel => UnsendableBody,
        BodyLabel => $"The request body is required, but it has no saved test value and the spec has no usable example for it. {Hint}",
        _ => $"The required {missing} has no saved test value and no example, const, default or enum value in the spec. {Hint}"
    };

    // Form fields need an object; a JSON body can be anything.
    private static bool Fits(string contentType, JsonElement? body) =>
        !FormBody.IsForm(contentType) || body is { ValueKind: JsonValueKind.Object };

    private static JsonElement? BodyExample(JsonElement root, string contentType, JsonElement media, List<string>? asText = null) =>
        Example(root, media, asText) is { } example && Fits(contentType, example) ? example : null;

    // An example from the spec: the object's own example, its first named example, or its schema's, with numbers turned into
    // text where the schema only allows that (SchemaExample).
    private static JsonElement? Example(JsonElement root, JsonElement owner, List<string>? asText = null) =>
        Given(root, owner) is not { } example ? null
            : owner.TryGetProperty("schema", out var schema) ? SchemaExample.Fit(root, schema, example, asText) : example;

    private static JsonElement? Given(JsonElement root, JsonElement owner)
    {
        if (owner.TryGetProperty("example", out var example))
            return example;
        if (owner.TryGetProperty("examples", out var examples) && examples.ValueKind == JsonValueKind.Object)
            foreach (var named in examples.EnumerateObject())
                if (Deref(root, named.Value) is { ValueKind: JsonValueKind.Object } resolved && resolved.TryGetProperty("value", out var value))
                    return value;
        return owner.TryGetProperty("schema", out var schema) ? SchemaExample.Of(root, schema) : null;
    }

    internal static JsonElement? Deref(JsonElement root, JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("$ref", out var reference)
            ? SpecDocument.Resolve(root, reference.GetString())
            : element;

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
