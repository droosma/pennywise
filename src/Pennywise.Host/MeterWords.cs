using Pennywise.Core;

namespace Pennywise.Host;

public static class MeterWords
{
    private const int OldAfterDays = 31;

    public static string Usage(IReadOnlyList<Reading> readings, IReadOnlyList<Reading>? minus, string unit, DateOnly today)
    {
        if (Meters.Usage(readings, minus) is { } usage)
        {
            var old = usage.Until < today.AddDays(-OldAfterDays);
            var period = usage.FullYear
                ? old ? $"12 months to {Dutch.Date(usage.Until)}" : "last 12 months"
                : old ? $"{Dutch.Date(usage.From)} to {Dutch.Date(usage.Until)}" : $"since {Dutch.Date(usage.From)}";
            return $"{period}: {Quantity(usage.Used, unit)}";
        }

        var counting = Meters.Counting(readings);
        if (minus is not null)
            return "not enough readings of both meters yet";

        return counting.Count == 0
            ? "no readings yet"
            : $"one reading so far, on {Dutch.Date(counting[0].Date)}";
    }

    public static decimal Whole(decimal number) => decimal.Truncate(Math.Round(number, 0, MidpointRounding.AwayFromZero));

    public static string Quantity(decimal number, string unit) => $"{Dutch.Number(Whole(number))} {unit}";

    public static string Unit(string unit) => unit.Trim().ToLowerInvariant() switch
    {
        "m3" => "m³",
        "kwh" => "kWh",
        _ => unit.Trim(),
    };

    public static bool SameUnit(string? first, string? second) =>
        first is not null && second is not null && Unit(first).Equals(Unit(second), StringComparison.OrdinalIgnoreCase);
}
