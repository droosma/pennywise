using Pennywise.Core;

namespace Pennywise.Host;

public sealed record RowSum(int Rows, IReadOnlyList<decimal> Differences)
{
    public bool Rounded => Differences.Any(difference => difference != 0);

    public bool Wrong => Differences.Any(difference => Math.Abs(difference) > Rows * 0.01m);

    public static IEnumerable<RowSum> Of(BudgetRow row) => row.Rows.Count == 0
        ? []
        : row.Rows.SelectMany(Of).Prepend(new RowSum(row.Rows.Count, [row.Rounding.PerMonth, row.Rounding.PerYear]));
}
