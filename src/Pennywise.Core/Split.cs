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
        var weights = ordered.Select(line => Math.Abs(line.PerYear(date))).ToList();
        if (weights.Sum() == 0m)
        {
            weights = ordered.Select(_ => 1m).ToList();
        }

        var sign = Math.Sign(amount);
        var parts = Apportion.InCents(Math.Abs(amount), weights);
        return ordered.Select((line, index) => (line.Id, sign * parts[index])).ToList();
    }
}
