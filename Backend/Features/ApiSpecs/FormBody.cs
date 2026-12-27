using System.Text;
using System.Text.Json;

namespace Backend.Features.ApiSpecs;

// Form request bodies. Their test value or example is a JSON object of fields, like a JSON body's, and is encoded only
// when the runner builds the request.
public static class FormBody
{
    public const string UrlEncoded = "application/x-www-form-urlencoded";
    public const string Multipart = "multipart/form-data";

    // Spec content types may carry parameters, such as "; charset=utf-8".
    public static bool Is(string contentType, string form) =>
        contentType.Split(';')[0].Trim().Equals(form, StringComparison.OrdinalIgnoreCase);

    public static bool IsForm(string contentType) => Is(contentType, UrlEncoded) || Is(contentType, Multipart);

    // The bytes to send and their Content-Type, which for multipart names the boundary. A null field is left out, and an
    // array repeats its field, as OpenAPI does by default. An object is sent as JSON. A file field is left out even when the
    // body names one: its text would reach the target as an ordinary field.
    // shortcut: the spec's `encoding` (style, explode, contentType) is ignored; read it when a target needs another form.
    public static (byte[] Body, string ContentType) Encode(string contentType, JsonElement body, JsonElement root, JsonElement? schema)
    {
        var parts = schema is { } declared ? Parts(root, declared, 0) : [];
        var fields = body.EnumerateObject()
            .Where(field => !IsFileField(root, parts, field.Name, 0))
            .SelectMany(field => field.Value.ValueKind == JsonValueKind.Array
                ? field.Value.EnumerateArray().Select(item => (field.Name, Value: item)) : [(field.Name, field.Value)])
            .Where(field => field.Value.ValueKind != JsonValueKind.Null)
            .ToList();
        if (Is(contentType, UrlEncoded))
            return (Encoding.UTF8.GetBytes(string.Join('&', fields.Select(field => $"{Escape(field.Name)}={Escape(Text(field.Value))}"))),
                UrlEncoded);

        var boundary = $"chaoslab-{Guid.NewGuid():N}";
        var multipart = new StringBuilder();
        foreach (var (name, value) in fields)
        {
            multipart.Append($"--{boundary}\r\nContent-Disposition: form-data; name=\"{FieldName(name)}\"\r\n");
            if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                multipart.Append("Content-Type: application/json\r\n");
            multipart.Append($"\r\n{Text(value)}\r\n");
        }
        multipart.Append($"--{boundary}--\r\n");
        return (Encoding.UTF8.GetBytes(multipart.ToString()), $"{Multipart}; boundary={boundary}");
    }

    // Whether a form can't be sent without a file, which a test value can't hold. An optional file is left out.
    public static bool NeedsFile(JsonElement root, JsonElement media)
    {
        if (!media.TryGetProperty("schema", out var schema))
            return false;
        var parts = Parts(root, schema, 0);
        return RequiresFile(root, parts, parts, 0);
    }

    // A schema that refers to itself would never end, and no real form nests its fields deeper than this.
    private const int MaxSchemaDepth = 8;

    // parts is everything that applies to the form together, so a field may be required in one part and declared in
    // another. added is what the latest choice brought in, whose own choices are still to be checked.
    private static bool RequiresFile(JsonElement root, List<JsonElement> parts, List<JsonElement> added, int depth)
    {
        if (parts.SelectMany(part => Items(part, "required")).Any(name => name.ValueKind == JsonValueKind.String
            && IsFileField(root, parts, name.GetString()!, depth)))
            return true;
        return depth < MaxSchemaDepth && added.SelectMany(Choices).Any(options => options.All(option =>
        {
            var chosen = Parts(root, option, depth + 1);
            return RequiresFile(root, [.. parts, .. chosen], chosen, depth + 1);
        }));
    }

    // Whether the form declares this field as a file. A field that only some options declare is one when all of those do.
    private static bool IsFileField(JsonElement root, List<JsonElement> parts, string name, int depth) =>
        Declares(root, parts, name, depth, []) is true;

    // Null when nothing declares the field. seen holds the options' $refs, each followed once: a repeat has the same answer.
    private static bool? Declares(JsonElement root, List<JsonElement> parts, string name, int depth, HashSet<string> seen)
    {
        var declared = parts.Where(part => part.TryGetProperty("properties", out var properties)
                && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(name, out _))
            .Select(part => part.GetProperty("properties").GetProperty(name)).ToList();
        if (declared.Count > 0)
            return declared.Any(property => IsFile(root, property, depth + 1));
        if (depth >= MaxSchemaDepth)
            return null;
        var options = parts.SelectMany(Choices).SelectMany(choice => choice)
            .Where(option => !option.TryGetProperty("$ref", out var reference) || seen.Add(reference.ToString()))
            .Select(option => Declares(root, Parts(root, option, depth + 1), name, depth + 1, seen))
            .OfType<bool>().ToList();
        return options.Count > 0 ? options.All(file => file) : null;
    }

    // The schema and, at any depth, the parts of its allOf and the targets of its $refs, whose own keywords count too in
    // OpenAPI 3.1. Each $ref counts once, since a repeat adds nothing.
    private static List<JsonElement> Parts(JsonElement root, JsonElement raw, int depth)
    {
        var parts = new List<JsonElement>();
        var references = new HashSet<string>();
        Add(raw, depth);
        return parts;

        void Add(JsonElement element, int level)
        {
            if (level > MaxSchemaDepth || element.ValueKind != JsonValueKind.Object)
                return;
            if (element.TryGetProperty("$ref", out var reference))
            {
                if (!references.Add(reference.ToString()))
                    return;
                if (TestValues.Deref(root, element) is { } target)
                    Add(target, level);
            }
            parts.Add(element);
            foreach (var part in Items(element, "allOf"))
                Add(part, level + 1);
        }
    }

    // The options of the schema's anyOf and of its oneOf. null is no option, since a null field is left out.
    internal static IEnumerable<List<JsonElement>> Choices(JsonElement schema) =>
        new[] { "anyOf", "oneOf" }
            .Select(keyword => Items(schema, keyword).Where(option => option.ValueKind == JsonValueKind.Object
                && !(option.TryGetProperty("type", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "null")).ToList())
            .Where(options => options.Count > 0);

    // OpenAPI 3.0 writes a file as format: binary, 3.1 as a contentMediaType without a contentEncoding. JSON and
    // text can be typed as a value.
    private static bool IsFile(JsonElement root, JsonElement raw, int depth) =>
        depth <= MaxSchemaDepth && Parts(root, raw, depth).Any(schema =>
            (schema.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == "binary")
            || (schema.TryGetProperty("contentMediaType", out var type) && type.ValueKind == JsonValueKind.String
                && !type.GetString()!.Contains("json", StringComparison.OrdinalIgnoreCase)
                && !type.GetString()!.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && !schema.TryGetProperty("contentEncoding", out _))
            || (schema.TryGetProperty("items", out var items) && IsFile(root, items, depth + 1))
            // A choice needs a file only when nothing else can be sent.
            || Choices(schema).Any(options => options.All(option => IsFile(root, option, depth + 1))));

    internal static IEnumerable<JsonElement> Items(JsonElement schema, string property) =>
        schema.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private static string Escape(string text) => Uri.EscapeDataString(text).Replace("%20", "+");

    // As browsers write it, so a name can't end the header early.
    private static string FieldName(string name) => name.Replace("\"", "%22").Replace("\r", "%0D").Replace("\n", "%0A");
}
