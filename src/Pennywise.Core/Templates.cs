using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pennywise.Core;

public sealed record CalcTemplate(string Name, IReadOnlyList<CalcRow> Rows, int Order = int.MaxValue)
{
    public static CalcTemplate Keep(string name, Calculation calculation, bool withPrices) => new(name, calculation.Rows
        .Select(row => row with
        {
            Quantity = null,
            Price = withPrices ? row.Price : null,
            PerUnit = withPrices ? row.PerUnit : null,
        })
        .ToList());
}

public static class Templates
{
    private const string Folder = "Pennywise.Core.Templates.";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    public static IReadOnlyList<CalcTemplate> All() => typeof(Templates).Assembly.GetManifestResourceNames()
        .Where(resource => resource.StartsWith(Folder, StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .Select(Read)
        .OrderBy(template => template.Order)
        .ToList();

    public static CalcTemplate PowerAndGas() => Read(Folder + "power-and-gas.json");

    public static CalcTemplate Water() => Read(Folder + "water.json");

    public static CalcTemplate Car() => Read(Folder + "car.json");

    public static CalcTemplate Empty() => Read(Folder + "empty.json");

    private static CalcTemplate Read(string resource)
    {
        using var stream = typeof(Templates).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"There is no template {resource}.");
        var file = JsonSerializer.Deserialize<TemplateFile>(stream, Options)
            ?? throw new JsonException($"The template {resource} is empty.");

        return new CalcTemplate(file.Name, file.Blocks
            .SelectMany(block => block.Rows.Select(row => new CalcRow(
                block.Name, row.Name, row.Hint, row.Kind, null, null, row.Unit, null, row.Shared)))
            .ToList(), file.Order);
    }

    private sealed record TemplateFile(string Name, IReadOnlyList<TemplateBlock> Blocks, int Order = int.MaxValue);

    private sealed record TemplateBlock(string Name, IReadOnlyList<TemplateRow> Rows);

    private sealed record TemplateRow(string Name, CalcKind Kind, string? Unit = null, string? Hint = null,
        string? Shared = null);
}
