namespace Pennywise.Core;

public sealed record DepositMonth(DateOnly Month, decimal Total, IReadOnlyList<Share> Shares, IReadOnlyList<string> Reasons);

public sealed record DepositBasis(DateOnly Date, IReadOnlyDictionary<long, ReserveState> Reserves,
    IReadOnlyList<Payment> Payments);

public static class Deposits
{
    public static DateOnly ReserveDate(DateOnly date) => FirstOf(date).AddDays(-1);

    public static IReadOnlyDictionary<long, decimal> Added(IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DateOnly date) => lines
        .Where(line => line.Kind == LineKind.Reserve && line.PerYear(date) > 0 && reserves.ContainsKey(line.Id))
        .ToDictionary(line => line.Id, line =>
        {
            var target = line.PerYear(FirstOf(date));
            return Math.Max(0m, Math.Min(target / 12, Left(target, reserves[line.Id])));
        });

    public static IReadOnlySet<long> Holding(IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DateOnly date) => lines
        .Where(line => reserves.ContainsKey(line.Id) && Left(line.PerYear(date), reserves[line.Id]) <= 0m)
        .Select(line => line.Id)
        .ToHashSet();

    public static DepositMonth For(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, IReadOnlyList<Income> incomes, DepositBasis? before = null)
    {
        var total = Cents(BudgetView.JointPerMonthOn(lines, month, Added(lines, reserves, month)));
        var reasons = before is null
            ? []
            : LineReasons(month, lines, reserves, before).Concat(IncomeReasons(month, incomes, before.Date)).ToList();
        return new DepositMonth(FirstOf(month), total, Shares.Divide(total, incomes, month), reasons);
    }

    private static IEnumerable<string> LineReasons(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DepositBasis before)
    {
        var added = Added(lines, reserves, month);
        var wasAdded = Added(lines, before.Reserves, before.Date);
        foreach (var line in lines.Where(line => line.Owner == BudgetView.Joint)
            .OrderBy(line => line.Name, StringComparer.Ordinal).ThenBy(line => line.Part, StringComparer.Ordinal))
        {
            var reserve = added.ContainsKey(line.Id);
            var then = wasAdded.TryGetValue(line.Id, out var earlier) ? earlier : line.PerMonth(before.Date);
            var now = added.TryGetValue(line.Id, out var later) ? later : line.PerMonth(month);
            var change = Cents(now - then);
            if (change == 0m)
            {
                continue;
            }

            var full = reserve && now == 0m;
            var wasFull = wasAdded.ContainsKey(line.Id) && then == 0m;
            var target = line.PerYear(FirstOf(month));
            var oldTarget = line.PerYear(FirstOf(before.Date));
            var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
            var difference = $"{Money.Euro(Math.Abs(change))} {(change > 0 ? "more" : "less")}";
            yield return (line.On(before.Date), line.On(month)) switch
            {
                (null, _) => $"{name} starts: {difference}",
                (_, null) => $"{name} stops: {difference}",
                _ when full && !wasFull => $"{name} is full: {difference}",
                _ when reserve && change > 0 && (wasFull || target == oldTarget) && Used(line.Id, month, before) =>
                    $"{name} was used: {difference}",
                _ when reserve && !full && target > oldTarget => Left(target, reserves[line.Id]) <= target / 12
                    ? $"{name} goes up: {Money.Euro(Cents(now))} once"
                    : $"{name} fills up to its new amount: {Money.Euro(Cents(now))} a month",
                _ when wasFull => $"{name} is not full any more: {difference}",
                _ when reserve && change < 0 && target == oldTarget => $"{name} is almost full: {difference}",
                _ when reserve && target == oldTarget => $"{name} has less set aside: {difference}",
                _ => $"{name} has a new amount: {difference}",
            };
        }
    }

    private static DateOnly FirstOf(DateOnly date) => new(date.Year, date.Month, 1);

    private static decimal Left(decimal target, ReserveState state) => Math.Floor(target * 100) / 100 - Cents(state.Balance);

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
