namespace Pennywise.Core;

public static class Split
{
    public static IReadOnlyList<(long LineId, decimal Amount)> ByBudget(decimal amount, IReadOnlyList<BudgetLine> lines, DateOnly date)
    {
        if (lines.Count == 0)
        {
            throw new ArgumentException("A payment is split over at least one line.", nameof(lines));
        }

        var ordered = lines.OrderBy(line => line.Id).ToList();
        var weights = ordered.Select(line => Weight(line, date)).ToList();
        if (weights.Sum() == 0m)
        {
            weights = ordered.Select(_ => 1m).ToList();
        }

        return Over(amount, ordered.Select(line => line.Id).ToList(), weights);
    }

    private static decimal Weight(BudgetLine line, DateOnly date)
    {
        var day = date >= line.StoppedFrom ? line.StoppedFrom.Value.AddDays(-1) : date;
        if (day < line.Start)
        {
            day = line.Start.Value;
        }

        return Math.Abs(BudgetLine.PerYear(line.Kind, line.IgnoringStop(day)!));
    }

    public static decimal? AboveLines(decimal amount, IReadOnlyList<BudgetLine> lines, DateOnly date)
    {
        var versions = lines.Where(line => line.Kind is not (LineKind.Refund or LineKind.Reserve))
            .Select(line => line.On(date))
            .OfType<AmountVersion>()
            .ToList();
        return amount < 0m && versions.Count == lines.Count && versions.Select(version => version.Rhythm).Distinct().Count() == 1
            ? -amount - versions.Sum(version => version.Amount)
            : null;
    }

    public static IReadOnlyList<(long LineId, decimal Amount)> InProportion(
        decimal amount, IReadOnlyList<(long LineId, decimal Amount)> example)
    {
        var weights = example.Select(part => part.Amount).ToList();
        if (weights.Count == 0 || weights.Any(weight => weight < 0m) || weights.Sum() == 0m)
        {
            throw new ArgumentException("An example split has parts of zero or more, and not only zero.", nameof(example));
        }

        return Over(amount, example.Select(part => part.LineId).ToList(), weights);
    }

    private static List<(long LineId, decimal Amount)> Over(decimal amount, List<long> lines, List<decimal> weights)
    {
        var sign = Math.Sign(amount);
        var parts = Apportion.InCents(Math.Abs(amount), weights);
        return lines.Select((line, index) => (line, sign * parts[index])).ToList();
    }
}
