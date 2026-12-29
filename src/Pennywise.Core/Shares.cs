namespace Pennywise.Core;

public sealed record Share(string Owner, decimal Fraction, decimal PerMonth);

public static class Shares
{
    public static IReadOnlyList<Share> Divide(decimal perMonth, IReadOnlyList<Income> incomes, DateOnly date)
    {
        var current = Current(incomes, date);
        var total = current.Sum(income => income.Amount);
        if (total == 0m)
        {
            return [];
        }

        var parts = Apportion.InCents(perMonth, current.Select(income => income.Amount).ToList());
        return current
            .Select((income, index) => new Share(income.Owner, income.Amount / total, parts[index]))
            .ToList();
    }

    internal static IReadOnlyList<Income> Current(IReadOnlyList<Income> incomes, DateOnly date) => incomes
        .Where(income => income.From is null || income.From <= date)
        .GroupBy(income => income.Owner)
        .Select(versions => versions.OrderBy(income => income.From ?? DateOnly.MinValue).Last())
        .OrderBy(income => income.Owner, StringComparer.Ordinal)
        .ToList();
}
