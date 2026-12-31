namespace Pennywise.Core;

public sealed record DepositMonth(DateOnly Month, decimal Total, IReadOnlyList<Share> Shares, IReadOnlyList<OwnCosts> Own,
    IReadOnlyList<string> Reasons)
{
    public decimal Should(string person) =>
        (Shares.FirstOrDefault(share => share.Owner == person)?.PerMonth ?? 0m)
        + (Own.FirstOrDefault(costs => costs.Owner == person)?.PerMonth ?? 0m);
}

public sealed record OwnCostLine(long LineId, string Name, decimal PerMonth, string? Part = null)
{
    public string Title => Part is null ? Name : $"{Name} ({Part})";
}

public sealed record OwnCosts(string Owner, decimal PerMonth, IReadOnlyList<OwnCostLine> Lines)
{
    private const decimal Unnamed = 1m;
    private const decimal Near = 0.10m;

    public IReadOnlyList<OwnCostLine> Missing(decimal cameIn, decimal should)
    {
        var missing = should - cameIn;
        if (cameIn <= 0m || missing < Unnamed)
        {
            return [];
        }

        return Lines.Select(line => (Amount: line.PerMonth, Named: (IReadOnlyList<OwnCostLine>)[line]))
            .Append((Amount: PerMonth, Named: Lines))
            .Where(candidate => IsNear(missing, candidate.Amount))
            .OrderBy(candidate => Math.Abs(missing - candidate.Amount))
            .Select(candidate => candidate.Named)
            .FirstOrDefault() ?? [];
    }

    private static bool IsNear(decimal amount, decimal of) => Math.Abs(amount - of) <= of * Near;
}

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
        return new DepositMonth(FirstOf(month), total, Shares.Divide(total, incomes, month),
            Own(month, lines, reserves), reasons);
    }

    public static IReadOnlyList<OwnCosts> Own(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves)
    {
        var added = Added(lines, reserves, month);
        return lines
            .Where(line => line.ThroughJoint && line.Owner != BudgetView.Joint && line.On(month) is not null)
            .Select(line => (line.Owner, Line: new OwnCostLine(line.Id, line.Name,
                Cents(added.TryGetValue(line.Id, out var perMonth) ? perMonth : line.PerMonth(month)), line.Part)))
            .Where(own => own.Line.PerMonth != 0m)
            .GroupBy(own => own.Owner, own => own.Line)
            .OrderBy(person => person.Key, StringComparer.Ordinal)
            .Select(person => new OwnCosts(person.Key, person.Sum(line => line.PerMonth),
                person.OrderByDescending(line => line.PerMonth).ThenBy(line => line.Title, StringComparer.Ordinal).ToList()))
            .ToList();
    }

    private static IEnumerable<string> LineReasons(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DepositBasis before)
    {
        var added = Added(lines, reserves, month);
        var wasAdded = Added(lines, before.Reserves, before.Date);
        foreach (var line in lines.Where(line => line.PaidFromJoint)
            .OrderBy(line => line.Owner != BudgetView.Joint).ThenBy(line => line.Owner, StringComparer.Ordinal)
            .ThenBy(line => line.Name, StringComparer.Ordinal).ThenBy(line => line.Part, StringComparer.Ordinal))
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
            var name = line.Owner == BudgetView.Joint ? line.Title : $"{line.Title} of {line.Owner}";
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
