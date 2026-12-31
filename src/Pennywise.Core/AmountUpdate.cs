namespace Pennywise.Core;

public sealed record NewAmount(long LineId, AmountVersion Version);

public static class AmountUpdate
{
    public static IReadOnlyList<BudgetLine> Apply(IReadOnlyList<BudgetLine> lines, IReadOnlyList<NewAmount> changes)
    {
        var added = changes.ToDictionary(change => change.LineId, change => change.Version);
        return lines
            .Select(line => added.TryGetValue(line.Id, out var version) ? line with { Versions = [.. line.Versions, version] } : line)
            .ToList();
    }

    public static (int Times, int Over) PerYearFraction(LineKind kind, Rhythm rhythm)
    {
        var (times, over) = rhythm.Months > 0 ? (12, rhythm.Months) : (36525, 700 * rhythm.Weeks);
        return (kind == LineKind.Refund ? -times : times, over);
    }
}
