using System.Text.Json;

namespace Backend.Features.ApiSpecs;

// A schema's example value: its own example, default, first `examples` item or first enum value. A schema without one takes
// it from its parts: an object from its required properties, an array from its items. Every value comes from the spec, so one
// required property without any leaves the whole schema without an example; nothing is made up (PROJECT.md 26).
public sealed class SchemaExample
{
    // A schema that refers to itself would never end.
    private const int MaxDepth = 32;

    // An example can sit as deep in the document as the document may go, and the composed value puts it deeper.
    private static readonly JsonSerializerOptions Deep = new() { MaxDepth = SpecDocument.MaxDepth + MaxDepth + 1 };

    private readonly JsonElement root;

    // What a composed value may still take, in schemas visited and characters copied. A few schemas that each use the next
    // one twice would otherwise grow without end. An example given for the whole schema is not limited.
    private int budget = SaveTestValues.MaxBodyBytes;

    private SchemaExample(JsonElement root) => this.root = root;

    public static JsonElement? Of(JsonElement root, JsonElement schema) => new SchemaExample(root).Value(schema, 0);

    private JsonElement? Value(JsonElement schema, int depth)
    {
        if (depth > MaxDepth || --budget < 0 || schema.ValueKind != JsonValueKind.Object)
            return null;
        // OpenAPI 3.1 allows these beside a $ref, where they are about this use of the schema, so they come first.
        if (Given(schema) is { } given)
            return given;
        if (schema.TryGetProperty("$ref", out _))
            return TestValues.Deref(root, schema) is { } target ? Value(target, depth + 1) : null;

        var parts = FormBody.Parts(root, schema, 0);
        var choices = parts.SelectMany(FormBody.Choices).ToList();
        // A single option beside null is how 3.1 writes an optional value. Between several, nothing in the spec decides.
        if (choices.Count > 0)
            return parts.Count == 1 && choices is [[var only]] && !schema.TryGetProperty("properties", out _) ? Value(only, depth + 1) : null;
        if (schema.TryGetProperty("items", out var items))
            return !(schema.TryGetProperty("minItems", out var least) && least.TryGetInt32(out var count) && count > 1)
                && Value(items, depth + 1) is { } item && Take(item) ? JsonSerializer.SerializeToElement(new[] { item }, Deep) : null;
        return Compose(parts, depth);
    }

    // parts: the schema and the parts of its allOf, where a property may be required in one and declared in another.
    private JsonElement? Compose(List<JsonElement> parts, int depth)
    {
        var fields = new Dictionary<string, JsonElement>();
        foreach (var part in parts.Skip(1))
        {
            if (Given(part) is not { } given)
                continue;
            if (!Take(given))
                return null;
            // allOf around a single $ref is how 3.0 adds a description to it, also for a text or number.
            if (given.ValueKind != JsonValueKind.Object)
                return given;
            foreach (var field in given.EnumerateObject())
                fields[field.Name] = field.Value;
        }

        foreach (var required in parts.SelectMany(part => FormBody.Items(part, "required")))
        {
            if (required.ValueKind != JsonValueKind.String || required.GetString() is not { } name || fields.ContainsKey(name))
                continue;
            var declared = parts.Where(part => part.TryGetProperty("properties", out var properties)
                    && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(name, out _))
                .Select(part => part.GetProperty("properties").GetProperty(name)).ToList();
            // A read-only property is required in responses only.
            if (declared.Any(property => IsReadOnly(property) || TestValues.Deref(root, property) is { } target && IsReadOnly(target)))
                continue;
            JsonElement? value = null;
            foreach (var property in declared)
                value ??= Value(property, depth + 1);
            if (value is not { } found || !Take(found))
                return null;
            fields[name] = found;
        }
        return fields.Count > 0 ? JsonSerializer.SerializeToElement(fields, Deep) : null;
    }

    private bool Take(JsonElement value) => (budget -= value.GetRawText().Length) >= 0;

    private static JsonElement? Given(JsonElement schema) =>
        schema.TryGetProperty("example", out var value) || schema.TryGetProperty("default", out value) ? value
        : FormBody.Items(schema, "examples").Concat(FormBody.Items(schema, "enum")).Cast<JsonElement?>().FirstOrDefault();

    private static bool IsReadOnly(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("readOnly", out var flag) && flag.ValueKind == JsonValueKind.True;
}
