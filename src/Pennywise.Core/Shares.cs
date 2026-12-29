namespace Pennywise.Core;

public sealed record Income(string Owner, decimal Amount, DateOnly? From);

public sealed record Share(string Owner, decimal Fraction, decimal PerMonth);

public static class Shares
{
    public static IReadOnlyList<Share> Divide(decimal perMonth, IReadOnlyList<Income> incomes, DateOnly date)
    {
        var current = incomes
            .Where(income => income.From is null || income.From <= date)
            .GroupBy(income => income.Owner)
            .Select(versions => versions.OrderBy(income => income.From ?? DateOnly.MinValue).Last())
            .OrderBy(income => income.Owner, StringComparer.Ordinal)
            .ToList();
        var total = current.Sum(income => income.Amount);
        if (total == 0m)
        {
            return [];
        }

        var cents = Math.Round(perMonth * 100, MidpointRounding.AwayFromZero);
        var exact = current.Select(income => cents * income.Amount / total).ToList();
        var parts = exact.Select(Math.Floor).ToArray();
        var leftover = (int)(cents - parts.Sum());

        foreach (var index in Enumerable.Range(0, parts.Length)
            .OrderByDescending(index => exact[index] - parts[index])
            .ThenByDescending(index => index)
            .Take(leftover))
        {
            parts[index]++;
        }

        return current
            .Select((income, index) => new Share(income.Owner, income.Amount / total, parts[index] / 100))
            .ToList();
    }
}
