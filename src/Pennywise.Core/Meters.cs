namespace Pennywise.Core;

public sealed record Meter(long Id, string Name, string Unit);

public sealed record Reading(long MeterId, DateOnly Date, decimal Value, bool NewMeter = false);

public sealed record EnteredReading(long Id, Reading Reading);

public sealed record MeterLink(long LineId, string Block, string Row, long MeterId, long? MinusMeterId = null);

public sealed record MeterUsage(DateOnly From, DateOnly Until, decimal Used, bool FullYear, decimal? PerYear);

public sealed record Fall(Reading Earlier, Reading Later);

public static class Meters
{
    public const int FewestDays = 90;
    private const decimal Margin = 0.10m;

    private static readonly string[] SeasonWords = ["gas", "panel", "solar"];

    public static IReadOnlyList<Reading> Counting(IEnumerable<Reading> readings) => readings
        .GroupBy(reading => reading.Date)
        .Select(day => day.Last())
        .OrderBy(reading => reading.Date)
        .ToList();

    public static Fall? FirstFall(IEnumerable<Reading> readings)
    {
        var counting = Counting(readings);
        return counting.Zip(counting.Skip(1))
            .Where(pair => !pair.Second.NewMeter && pair.Second.Value < pair.First.Value)
            .Select(pair => new Fall(pair.First, pair.Second))
            .FirstOrDefault();
    }

    public static Fall? FallAt(IEnumerable<Reading> earlier, Reading added)
    {
        var counting = Counting(earlier.Append(added));
        var at = counting.ToList().FindIndex(reading => reading.Date == added.Date);
        if (at > 0 && !added.NewMeter && added.Value < counting[at - 1].Value)
            return new Fall(counting[at - 1], added);

        return at + 1 < counting.Count && !counting[at + 1].NewMeter && counting[at + 1].Value < added.Value
            ? new Fall(added, counting[at + 1])
            : null;
    }

    public static MeterUsage? Usage(IEnumerable<Reading> readings, IEnumerable<Reading>? minus = null)
    {
        var meters = new[] { readings, minus }.OfType<IEnumerable<Reading>>().Select(Counting).ToList();
        if (meters.Any(meter => meter.Count < 2))
            return null;

        var until = meters.Min(meter => meter[^1].Date);
        var yearBefore = until.AddYears(-1);
        var first = meters.Max(meter => meter[0].Date);
        var from = first > yearBefore ? first : yearBefore;
        var days = until.DayNumber - from.DayNumber;
        if (days <= 0)
            return null;

        var used = Between(meters[0], from, until) - (meters.Count > 1 ? Between(meters[1], from, until) : 0m);
        var full = from == yearBefore;
        return new MeterUsage(from, until, used, full,
            full ? used : days >= FewestDays ? used * 365 / days : null);
    }

    public static bool Differs(decimal expected, decimal? quantity) =>
        quantity is not { } budgeted || Math.Abs(expected - budgeted) > Margin * Math.Abs(budgeted);

    public static bool Seasonal(params string[] names) =>
        names.Any(name => SeasonWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));

    private static decimal Between(IReadOnlyList<Reading> counting, DateOnly from, DateOnly until) =>
        CountedAt(counting, until) - CountedAt(counting, from);

    private static decimal CountedAt(IReadOnlyList<Reading> counting, DateOnly date)
    {
        var total = 0m;
        for (var index = 1; index < counting.Count; index++)
        {
            var (before, after) = (counting[index - 1], counting[index]);
            var step = after.NewMeter ? after.Value : after.Value - before.Value;
            if (date >= after.Date)
            {
                total += step;
                continue;
            }

            if (date > before.Date)
                total += step * (date.DayNumber - before.Date.DayNumber) / (after.Date.DayNumber - before.Date.DayNumber);
            break;
        }

        return total;
    }
}
