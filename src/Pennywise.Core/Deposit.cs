namespace Pennywise.Core;

public sealed record DepositMonth(DateOnly Month, decimal Total, IReadOnlyList<Share> Shares, IReadOnlyList<string> Reasons);

public sealed record DepositBasis(DateOnly Date, IReadOnlyDictionary<long, ReserveState> Reserves,
    IReadOnlyList<Payment> Payments);

public static class Deposits
{
    public static DateOnly ReserveDate(DateOnly date) => new DateOnly(date.Year, date.Month, 1).AddDays(-1);

    public static IReadOnlySet<long> Full(IReadOnlyList<BudgetLine> lines, IReadOnlyDictionary<long, ReserveState> reserves,
        DateOnly date) => lines
        .Where(line => line.Kind == LineKind.Reserve && line.PerYear(date) > 0
            && reserves.TryGetValue(line.Id, out var state) && state.Balance >= Math.Floor(line.PerYear(date) * 100) / 100)
        .Select(line => line.Id)
        .ToHashSet();

    public static DepositMonth For(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, IReadOnlyList<Income> incomes, DepositBasis? before = null)
    {
        var total = Cents(BudgetView.JointPerMonthOn(lines, month, Full(lines, reserves, month)));
        var reasons = before is null
            ? []
            : LineReasons(month, lines, reserves, before).Concat(IncomeReasons(month, incomes, before.Date)).ToList();
        return new DepositMonth(new DateOnly(month.Year, month.Month, 1), total, Shares.Divide(total, incomes, month), reasons);
    }

    private static IEnumerable<string> LineReasons(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DepositBasis before)
    {
        var full = Full(lines, reserves, month);
        var wasFull = Full(lines, before.Reserves, before.Date);
        foreach (var line in lines.Where(line => line.Owner == BudgetView.Joint)
            .OrderBy(line => line.Name, StringComparer.Ordinal).ThenBy(line => line.Part, StringComparer.Ordinal))
        {
            var then = wasFull.Contains(line.Id) ? 0m : line.PerMonth(before.Date);
            var now = full.Contains(line.Id) ? 0m : line.PerMonth(month);
            var change = Cents(now - then);
            if (change == 0m)
            {
                continue;
            }

            var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
            var what = (line.On(before.Date), line.On(month)) switch
            {
                (null, _) => "starts",
                (_, null) => "stops",
                _ when full.Contains(line.Id) && !wasFull.Contains(line.Id) => "is full",
                _ when wasFull.Contains(line.Id) && !full.Contains(line.Id) =>
                    Used(line.Id, month, before)
                        ? "was used"
                        : "is not full any more",
                _ => "has a new amount",
            };
            yield return $"{name} {what}: {Money.Euro(Math.Abs(change))} {(change > 0 ? "more" : "less")}";
        }
    }

    private static bool Used(long lineId, DateOnly month, DepositBasis before) => before.Payments.Any(payment =>
        payment.Transaction.Date > ReserveDate(before.Date) && payment.Transaction.Date <= ReserveDate(month)
        && payment.Parts.Any(part => part.LineId == lineId && part.Amount < 0));

    private static IEnumerable<string> IncomeReasons(DateOnly month, IReadOnlyList<Income> incomes, DateOnly before)
    {
        var then = Shares.Current(incomes, before).ToDictionary(income => income.Owner, income => income.Amount);
        var now = Shares.Current(incomes, month);
        if (Fractions(incomes, before).SequenceEqual(Fractions(incomes, month)))
        {
            return [];
        }

        return now
            .Where(income => !then.TryGetValue(income.Owner, out var amount) || amount != income.Amount)
            .Select(income => $"The income of {income.Owner} changes, so the shares change");
    }

    private static IEnumerable<(string Owner, decimal Fraction)> Fractions(IReadOnlyList<Income> incomes, DateOnly date) =>
        Shares.Divide(0m, incomes, date).Select(share => (share.Owner, share.Fraction));

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
