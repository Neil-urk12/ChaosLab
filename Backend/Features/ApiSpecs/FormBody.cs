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
    // array repeats its field, as OpenAPI does by default. An object is sent as JSON.
    // shortcut: the spec's `encoding` (style, explode, contentType) is ignored; read it when a target needs another form.
    public static (byte[] Body, string ContentType) Encode(string contentType, JsonElement body)
    {
        var fields = body.EnumerateObject()
            .SelectMany(field => field.Value.ValueKind == JsonValueKind.Array
                ? field.Value.EnumerateArray().Select(item => (field.Name, Value: item)) : [(field.Name, field.Value)])
            .Where(field => field.Value.ValueKind != JsonValueKind.Null)
            .ToList();
        if (Is(contentType, UrlEncoded))
            return (Encoding.UTF8.GetBytes(string.Join('&', fields.Select(field => $"{Escape(field.Name)}={Escape(Text(field.Value))}"))),
                UrlEncoded);

        var boundary = $"chaoslab-{Guid.NewGuid():N}";
        var parts = new StringBuilder();
        foreach (var (name, value) in fields)
        {
            parts.Append($"--{boundary}\r\nContent-Disposition: form-data; name=\"{FieldName(name)}\"\r\n");
            if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                parts.Append("Content-Type: application/json\r\n");
            parts.Append($"\r\n{Text(value)}\r\n");
        }
        parts.Append($"--{boundary}--\r\n");
        return (Encoding.UTF8.GetBytes(parts.ToString()), $"{Multipart}; boundary={boundary}");
    }

    // Whether a multipart body can't be sent without a file, which a test value can't hold. An optional file is left out.
    public static bool NeedsFile(JsonElement root, JsonElement media) =>
        media.TryGetProperty("schema", out var schema) && RequiresFile(root, schema, 0);

    // A schema that refers to itself would never end, and no real form nests its fields deeper than this.
    private const int MaxSchemaDepth = 8;

    private static bool RequiresFile(JsonElement root, JsonElement raw, int depth)
    {
        if (depth > MaxSchemaDepth || TestValues.Deref(root, raw) is not { ValueKind: JsonValueKind.Object } schema)
            return false;
        if (Items(schema, "allOf").Any(part => RequiresFile(root, part, depth + 1)))
            return true;
        return schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            && Items(schema, "required").Any(name => name.ValueKind == JsonValueKind.String
                && properties.TryGetProperty(name.GetString()!, out var property) && IsFile(root, property, depth + 1));
    }

    // OpenAPI 3.0 writes a file as format: binary, 3.1 as a contentMediaType without a contentEncoding.
    private static bool IsFile(JsonElement root, JsonElement raw, int depth)
    {
        if (depth > MaxSchemaDepth || TestValues.Deref(root, raw) is not { ValueKind: JsonValueKind.Object } schema)
            return false;
        if (schema.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == "binary")
            return true;
        if (schema.TryGetProperty("contentMediaType", out var type) && type.ValueKind == JsonValueKind.String
            && !type.GetString()!.Contains("json", StringComparison.OrdinalIgnoreCase) && !schema.TryGetProperty("contentEncoding", out _))
            return true;
        if (schema.TryGetProperty("items", out var items) && IsFile(root, items, depth + 1))
            return true;
        if (Items(schema, "allOf").Any(part => IsFile(root, part, depth + 1)))
            return true;
        // A choice needs a file only when nothing else can be sent; null can't be, since a null field is left out.
        var options = Items(schema, "anyOf").Concat(Items(schema, "oneOf"))
            .Where(option => !(option.ValueKind == JsonValueKind.Object && option.TryGetProperty("type", out var kind)
                && kind.ValueKind == JsonValueKind.String && kind.GetString() == "null")).ToList();
        return options.Count > 0 && options.All(option => IsFile(root, option, depth + 1));
    }

    private static IEnumerable<JsonElement> Items(JsonElement schema, string property) =>
        schema.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private static string Escape(string text) => Uri.EscapeDataString(text).Replace("%20", "+");

    // As browsers write it, so a name can't end the header early.
    private static string FieldName(string name) => name.Replace("\"", "%22").Replace("\r", "%0D").Replace("\n", "%0A");
}
