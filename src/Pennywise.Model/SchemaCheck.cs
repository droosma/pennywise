using System.Text.Json;

namespace Pennywise.Model;

internal static class SchemaCheck
{
    public static void EnsureSupported(JsonElement schema)
    {
        foreach (var keyword in schema.EnumerateObject())
        {
            switch (keyword.Name)
            {
                case "type" or "required" or "enum" or "minimum" or "maximum" or "minItems" or "maxItems"
                    or "title" or "description":
                    break;
                case "additionalProperties" when keyword.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    break;
                case "items":
                    EnsureSupported(keyword.Value);
                    break;
                case "properties":
                    foreach (var property in keyword.Value.EnumerateObject())
                        EnsureSupported(property.Value);
                    break;
                default:
                    throw new NotSupportedException($"The schema keyword '{keyword.Name}' is not checked.");
            }
        }
    }

    public static bool Fits(JsonElement value, JsonElement schema) =>
        schema.EnumerateObject().All(keyword => keyword.Name switch
        {
            "type" => IsType(value, keyword.Value.GetString()),
            "enum" => keyword.Value.EnumerateArray().Any(choice => JsonElement.DeepEquals(choice, value)),
            "minimum" => value.ValueKind != JsonValueKind.Number || value.GetDecimal() >= keyword.Value.GetDecimal(),
            "maximum" => value.ValueKind != JsonValueKind.Number || value.GetDecimal() <= keyword.Value.GetDecimal(),
            "minItems" => value.ValueKind != JsonValueKind.Array || value.GetArrayLength() >= keyword.Value.GetInt32(),
            "maxItems" => value.ValueKind != JsonValueKind.Array || value.GetArrayLength() <= keyword.Value.GetInt32(),
            "items" => value.ValueKind != JsonValueKind.Array
                || value.EnumerateArray().All(item => Fits(item, keyword.Value)),
            "required" => value.ValueKind != JsonValueKind.Object
                || keyword.Value.EnumerateArray().All(name => value.TryGetProperty(name.GetString()!, out _)),
            "properties" => value.ValueKind != JsonValueKind.Object
                || keyword.Value.EnumerateObject().All(property =>
                    !value.TryGetProperty(property.Name, out var found) || Fits(found, property.Value)),
            "additionalProperties" => value.ValueKind != JsonValueKind.Object
                || keyword.Value.GetBoolean()
                || value.EnumerateObject().All(found =>
                    schema.TryGetProperty("properties", out var known) && known.TryGetProperty(found.Name, out _)),
            _ => true,
        });

    private static bool IsType(JsonElement value, string? type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number
            && value.TryGetDecimal(out var number) && number == decimal.Truncate(number),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false,
    };
}
