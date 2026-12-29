using System.Globalization;
using System.Text.Json;

namespace Backend.Features.ApiSpecs;

// A schema's example value: its const, or its own example, default, first `examples` item or first enum value. A schema
// without one takes it from its parts: an object from its required properties, an array from its items. Every value comes
// from the spec, so one required property without any leaves the whole schema without an example; nothing is made up
// (PROJECT.md 26).
public sealed class SchemaExample
{
    // A schema that refers to itself would never end.
    private const int MaxDepth = 32;

    // An example can sit as deep in the document as the document may go, and the composed value puts it deeper.
    private static readonly JsonSerializerOptions Deep = new() { MaxDepth = SpecDocument.MaxDepth + MaxDepth + 1 };

    private static readonly JsonElement Any = JsonSerializer.SerializeToElement(new { });

    private readonly JsonElement root;

    // What a composed value may still take, in schemas visited and characters copied. A few schemas that each use the next
    // one twice would otherwise grow without end. An example given for the whole schema is not limited.
    private int budget = SaveTestValues.MaxBodyBytes;

    private SchemaExample(JsonElement root) => this.root = root;

    // One of the schemas that together describe a value. Given is the value it gives itself. Cover is the value given by a
    // schema built on this one, which already stands for it. Subtypes are the $refs of the schemas built on it, outermost first.
    private sealed record Part(JsonElement Schema, JsonElement? Given = null, JsonElement? Cover = null, string[]? Subtypes = null)
    {
        public bool HasValue => Given is { ValueKind: not JsonValueKind.Null };

        // Whether it adds anything to the value, unlike a description around a $ref.
        public bool Matters => HasValue || FormBody.Items(Schema, "required").Any()
            || new[] { "properties", "items", "minItems", "enum", "const" }.Any(keyword => Schema.TryGetProperty(keyword, out _));
    }

    public static JsonElement? Of(JsonElement root, JsonElement schema) => new SchemaExample(root).Value([new(schema)], 0);

    // An example as the schema's types want it: YAML reads an unquoted 6004 as a number, so where only text is allowed it is
    // turned back. Each number or boolean that was turned is added to asText, and so is a const, which was turned when it was
    // stored. Past the budget the rest stays as it is.
    public static JsonElement Fit(JsonElement root, JsonElement schema, JsonElement value, List<string>? asText = null) =>
        new SchemaExample(root).Fit([new(schema)], value, asText ?? []);

    private JsonElement Fit(IEnumerable<Part> sources, JsonElement value, List<string> asText)
    {
        var schemas = Parts(sources).Parts.Select(part => part.Schema).ToList();
        var before = asText.Count;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False when schemas.Any(schema => Types(schema) is ["string"]):
                asText.Add(value.GetRawText());
                return JsonSerializer.SerializeToElement(value.GetRawText());
            case JsonValueKind.String when schemas.Any(schema => Types(schema) is ["string"]
                && schema.TryGetProperty("const", out var only) && JsonElement.DeepEquals(only, value)):
                asText.Add(value.GetString()!);
                return value;
            case JsonValueKind.Object:
                var fields = value.EnumerateObject().Select(field => KeyValuePair.Create(field.Name, Fit(
                    schemas.Where(schema => schema.TryGetProperty("properties", out var properties) && Has(properties, field.Name))
                        .Select(schema => new Part(schema.GetProperty("properties").GetProperty(field.Name))), field.Value, asText))).ToList();
                return asText.Count == before ? value : JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement>(fields), Deep);
            case JsonValueKind.Array:
                var each = schemas.Where(schema => schema.TryGetProperty("items", out _)).Select(schema => new Part(schema.GetProperty("items"))).ToList();
                var items = value.EnumerateArray().Select(item => Fit(each, item, asText)).ToList();
                return asText.Count == before ? value : JsonSerializer.SerializeToElement(items, Deep);
            default:
                return value;
        }
    }

    // The types a schema allows beside null.
    private static string[] Types(JsonElement schema) =>
        !schema.TryGetProperty("type", out var type) ? []
            : (type.ValueKind == JsonValueKind.Array ? type.EnumerateArray() : Enumerable.Repeat(type, 1))
                .Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!).Where(name => name != "null").ToArray();

    // sources: every schema for the same value, most specific first.
    private JsonElement? Value(IEnumerable<Part> sources, int depth)
    {
        if (depth > MaxDepth)
            return null;
        var (parts, complete) = Parts(sources);
        if (!complete)
            return null;
        var open = parts.Where(part => part.Cover is null).ToList();
        var matters = open.Where(part => part.Matters).ToList();
        if (matters.Count == 0)
            return open.Select(part => part.Given).FirstOrDefault(given => given is not null);
        if (matters is [{ Given: not null } only])
            return only.Given;

        if (matters.Find(part => part.HasValue)?.Given is { ValueKind: not JsonValueKind.Object })
            return matters.SelectMany(part => Values(part.Schema).Prepend(part.Given ?? default)
                    .Where(value => value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                        && matters.All(other => ReferenceEquals(other, part) || Allows(other.Schema, value))))
                .Cast<JsonElement?>().FirstOrDefault();

        var items = matters.Where(part => part.Schema.TryGetProperty("items", out _)).Select(part => new Part(part.Schema.GetProperty("items"))).ToList();
        if (items.Count > 0)
            return !matters.Any(part => part.Schema.TryGetProperty("minItems", out var least) && least.TryGetInt32(out var count) && count > 1)
                && Value(items, depth + 1) is { } item && Take(item) ? JsonSerializer.SerializeToElement(new[] { item }, Deep) : null;
        return Compose(parts, depth);
    }

    // An object from the examples of its parts and its required properties. A property may be required in one part and declared
    // in others, and all its declarations count.
    private JsonElement? Compose(List<Part> parts, int depth)
    {
        // Bases first, which is the order people write the fields in.
        var bases = Enumerable.Reverse(parts).ToList();
        var required = bases.SelectMany(part => FormBody.Items(part.Schema, "required"))
            .Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!).Distinct().ToList();
        var names = bases.Where(part => part.Cover is null).SelectMany(part => Fields(part.Given)).Select(field => field.Name)
            .Concat(required).Distinct().ToList();

        var needed = required.ToHashSet();
        var sources = names.ToDictionary(name => name, _ => new List<Part>());
        var declared = names.ToDictionary(name => name, _ => new List<Part>());
        foreach (var part in parts)
        {
            // A subtype that says which value it takes is more specific than its name.
            if (Discriminator(part) is var (property, subtype) && sources.TryGetValue(property, out var typed)
                && !Parts(typed).Parts.Any(own => own.HasValue || own.Schema.TryGetProperty("const", out _)))
                typed.Add(new(subtype));
            foreach (var field in Fields(part.Given))
                if (!Has(part.Cover, field.Name) && sources.TryGetValue(field.Name, out var given))
                    given.Add(new(Any, field.Value));
            foreach (var field in part.Schema.TryGetProperty("properties", out var properties) ? Fields(properties) : [])
            {
                if (!sources.TryGetValue(field.Name, out var schemas))
                    continue;
                declared[field.Name].Add(new(field.Value));
                if (!Has(part.Cover, field.Name) && !Has(part.Given, field.Name))
                    schemas.Add(new(field.Value));
            }
        }

        var fields = new Dictionary<string, JsonElement>();
        foreach (var name in names)
        {
            // A read-only property is required in responses only.
            if (Parts(declared[name]).Parts.Any(part => part.Schema.TryGetProperty("readOnly", out var flag) && flag.ValueKind == JsonValueKind.True))
                continue;
            if (Value(sources[name], depth + 1) is { } value && Take(value))
                fields[name] = value;
            else if (budget < 0 || needed.Contains(name))
                return null;
        }
        return fields.Count > 0 ? JsonSerializer.SerializeToElement(fields, Deep) : null;
    }

    // The schemas and what they are built on: a $ref's target, the parts of an allOf, and a single option beside null, which is
    // how 3.1 writes an optional value. What a schema says itself comes before what it refers to, and a later part before an
    // earlier one. Not complete when a part can't be read, or when nothing in the spec decides between several options.
    private (List<Part> Parts, bool Complete) Parts(IEnumerable<Part> sources)
    {
        var parts = new List<Part>();
        var seen = new HashSet<(string, bool)>();
        var complete = true;
        foreach (var source in sources)
        {
            if (source.Given is null)
                Add(source.Schema, null, [], null, 0);
            else
                parts.Add(source);
        }
        return (parts, complete && budget >= 0);

        // name: the $ref this schema, or the one it is written in, was reached by.
        void Add(JsonElement schema, JsonElement? cover, string[] subtypes, string? name, int level)
        {
            if (schema.ValueKind != JsonValueKind.Object)
                return;
            var reference = schema.TryGetProperty("$ref", out var to) ? to.ToString() : null;
            // Each $ref counts once, since a repeat adds nothing.
            if (reference is not null && !seen.Add((reference, cover is not null)))
                return;
            if (level > MaxDepth || --budget < 0)
            {
                complete = false;
                return;
            }

            // Beside a $ref, null only says that the value may be left out.
            var given = Values(schema).Where(value => reference is null || value.ValueKind != JsonValueKind.Null)
                .Cast<JsonElement?>().FirstOrDefault();
            parts.Add(new(schema, given, cover, subtypes));
            cover ??= given;

            var choices = FormBody.Choices(schema).ToList();
            var bases = FormBody.Items(schema, "allOf").Concat(choices.Where(options => options.Count == 1).Select(options => options[0]))
                .Reverse().ToLookup(part => part.ValueKind == JsonValueKind.Object && part.TryGetProperty("$ref", out _));
            foreach (var part in bases[false])
                Add(part, cover, subtypes, name, level + 1);
            var target = reference is null ? null : SpecDocument.Resolve(root, reference);
            if (target is { } found)
                Add(found, cover, subtypes, reference, level + 1);
            foreach (var part in bases[true])
                Add(part, cover, name is null ? subtypes : [.. subtypes, name], null, level + 1);
            if (cover is null && (choices.Any(options => options.Count > 1) || (reference is not null && target is null)))
                complete = false;
        }
    }

    // The value that tells a base schema's subtypes apart is the subtype's name in the mapping, or else the schema's own name.
    private static (string Property, JsonElement Schema)? Discriminator(Part part)
    {
        if (part.Subtypes is not { Length: > 0 } subtypes || !part.Schema.TryGetProperty("discriminator", out var discriminator)
            || discriminator.ValueKind != JsonValueKind.Object || !discriminator.TryGetProperty("propertyName", out var property)
            || property.ValueKind != JsonValueKind.String)
            return null;
        var mapping = discriminator.TryGetProperty("mapping", out var list) ? Fields(list).ToList() : [];
        var name = subtypes.SelectMany(subtype => mapping.Where(entry => Name(entry.Value.ToString()) == Name(subtype)))
            .Select(entry => entry.Name).FirstOrDefault() ?? Name(subtypes[0]);
        return (property.GetString()!, JsonSerializer.SerializeToElement(new { example = name, @const = name }));

        static string Name(string reference) => reference[(reference.LastIndexOf('/') + 1)..];
    }

    private bool Take(JsonElement value) => (budget -= value.GetRawText().Length) >= 0;

    private static IEnumerable<JsonElement> Values(JsonElement schema)
    {
        if (Const(schema) is { } only)
            yield return only;
        foreach (var other in Listed(schema))
            yield return other;
    }

    private static IEnumerable<JsonElement> Listed(JsonElement schema)
    {
        if (schema.TryGetProperty("example", out var value))
            yield return value;
        if (schema.TryGetProperty("default", out value))
            yield return value;
        foreach (var listed in FormBody.Items(schema, "examples").Concat(FormBody.Items(schema, "enum")))
            yield return listed;
    }

    // The OpenAPI library stores every const as text: 1 as "1" and true as "True". The schema's type says what it was. Without
    // one, a text that could also be a number or a boolean has no certain value.
    private static JsonElement? Const(JsonElement schema)
    {
        if (!schema.TryGetProperty("const", out var value) || value.ValueKind != JsonValueKind.String)
            return schema.TryGetProperty("const", out value) ? value : null;
        var text = value.GetString()!;
        var types = Types(schema);
        if (types is ["string"])
            return TextConst(schema, value);
        var isNumber = decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number);
        var isBoolean = bool.TryParse(text, out var flag);
        return types switch
        {
            ["integer" or "number"] => isNumber ? JsonSerializer.SerializeToElement(number) : null,
            ["boolean"] => isBoolean ? JsonSerializer.SerializeToElement(flag) : null,
            _ => isNumber || isBoolean ? null : value
        };
    }

    // A text const written without quotes may have lost its form: 0917 is stored as "917" and true as "True". The schema's own
    // example, default or enum may still show it. If not, a number is used as stored, which import warns about, but "True" is
    // left to the user, since the spec more likely has true.
    private static JsonElement? TextConst(JsonElement schema, JsonElement value)
    {
        var text = value.GetString()!;
        if (SpecDocument.Stored(text) is not { } stored)
            return value;
        var others = Listed(schema).Where(other => other.ValueKind == JsonValueKind.String).ToList();
        if (others.Any(other => other.ValueEquals(text)))
            return value;
        foreach (var other in others)
            if (string.Equals(SpecDocument.Stored(other.GetString()!), stored, StringComparison.OrdinalIgnoreCase))
                return other;
        return text is "True" or "False" ? null : value;
    }

    private bool Allows(JsonElement schema, JsonElement value) =>
        (!schema.TryGetProperty("enum", out var list) || list.ValueKind != JsonValueKind.Array
            || list.EnumerateArray().Any(item => --budget >= 0 && JsonElement.DeepEquals(item, value)))
        // As text, which is how a const is stored; ToString writes a boolean the same way, as "True".
        && (!schema.TryGetProperty("const", out var only) || only.ToString() == value.ToString());

    private static IEnumerable<JsonProperty> Fields(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } found ? found.EnumerateObject() : [];

    private static bool Has(JsonElement? value, string name) =>
        value is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty(name, out _);
}
