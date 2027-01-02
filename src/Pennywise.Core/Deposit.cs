namespace Pennywise.Core;

public sealed record DepositMonth(DateOnly Month, decimal Total, IReadOnlyList<Share> Shares, IReadOnlyList<OwnCosts> Own,
    IReadOnlyList<DepositReason> Reasons)
{
    public decimal ToDeposit => Total + Own.Sum(costs => costs.PerMonth);

    public decimal Should(string person) =>
        (Shares.FirstOrDefault(share => share.Owner == person)?.PerMonth ?? 0m)
        + (Own.FirstOrDefault(costs => costs.Owner == person)?.PerMonth ?? 0m);
}

public enum DepositChange { Amount, New, Stops, Full, WasUsed, Income }

public sealed record DepositReason(IReadOnlyList<long> LineIds, string Name, IReadOnlyList<string> Persons,
    DepositChange Change, decimal? PerMonth, bool OnlyThisMonth = false, DepositParts? Parts = null);

public sealed record DepositParts(string Group, IReadOnlyList<string> Names, IReadOnlyList<DepositBudget> Budgets);

public sealed record DepositBudget(string Owner, long LineId);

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
    IReadOnlyList<Payment> Payments, HouseholdMonths? Months = null);

public static class Deposits
{
    public static DateOnly ReserveDate(DateOnly month, HouseholdMonths? months = null) =>
        (months ?? HouseholdMonths.Calendar).StartOf(month).AddDays(-1);

    public static IReadOnlyDictionary<long, decimal> Added(IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DateOnly date) => lines
        .Where(line => line.Kind == LineKind.Reserve && line.PerYear(date) > 0 && reserves.ContainsKey(line.Id))
        .ToDictionary(line => line.Id, line =>
        {
            var month = FirstOf(date);
            return Math.Max(0m, Math.Min(line.PerYear(month) / 12, Left(line.Goal(month), reserves[line.Id])));
        });

    public static IReadOnlySet<long> Holding(IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, DateOnly date) => lines
        .Where(line => line.Kind == LineKind.Reserve && reserves.ContainsKey(line.Id)
            && Left(line.Goal(date), reserves[line.Id]) <= 0m)
        .Select(line => line.Id)
        .ToHashSet();

    public static DepositMonth For(DateOnly month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyDictionary<long, ReserveState> reserves, IReadOnlyList<Income> incomes, DepositBasis? before = null)
    {
        var total = Cents(BudgetView.JointPerMonthOn(lines, month, Added(lines, reserves, month)));
        var reasons = before is null
            ? []
            : Together(LineReasons(month, lines, reserves, before)).Concat(IncomeReasons(month, incomes, before.Date))
                .ToList();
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

    private static IEnumerable<(BudgetLine Line, DepositChange Change, decimal PerMonth, bool Once)> LineReasons(
        DateOnly month, IReadOnlyList<BudgetLine> lines, IReadOnlyDictionary<long, ReserveState> reserves,
        DepositBasis before)
    {
        var added = Added(lines, reserves, month);
        var wasAdded = Added(lines, before.Reserves, before.Date);
        foreach (var line in lines.Where(line => line.PaidFromJoint))
        {
            var reserve = added.ContainsKey(line.Id);
            var then = wasAdded.TryGetValue(line.Id, out var earlier) ? earlier : line.PerMonth(before.Date);
            var now = added.TryGetValue(line.Id, out var later) ? later : line.PerMonth(month);
            var change = Cents(now - then);
            if (change == 0m)
            {
                continue;
            }

            var wasFull = wasAdded.ContainsKey(line.Id) && then == 0m;
            var target = line.Goal(FirstOf(month));
            var oldTarget = line.Goal(FirstOf(before.Date));
            var kind = (line.On(before.Date), line.On(month)) switch
            {
                (null, _) => DepositChange.New,
                (_, null) => DepositChange.Stops,
                _ when reserve && now == 0m && !wasFull => DepositChange.Full,
                _ when reserve && change > 0 && (wasFull || target == oldTarget) && Used(line.Id, month, before) =>
                    DepositChange.WasUsed,
                _ => DepositChange.Amount,
            };
            var once = kind == DepositChange.Amount && reserve && target > oldTarget && then == 0m && now > 0m
                && Left(target, reserves[line.Id]) <= line.PerYear(FirstOf(month)) / 12;
            yield return (line, kind, change, once);
        }
    }

    private static IEnumerable<DepositReason> Together(
        IEnumerable<(BudgetLine Line, DepositChange Change, decimal PerMonth, bool Once)> changes) => changes
        .GroupBy(change => (change.Line.Owner, change.Line.Group, change.Line.Title, change.Line.Kind, change.Change,
            change.Once, change.PerMonth))
        .SelectMany(alike => alike.OrderBy(change => change.Line.Id).Select((change, nth) => (change.Line, change.Change,
            change.PerMonth, change.Once, Nth: nth)))
        .GroupBy(change => (change.Line.Group, change.Line.Name, change.Line.Kind, change.Change, change.Once,
            change.PerMonth, change.Nth, Joint: change.Line.Owner == BudgetView.Joint))
        .Select(same =>
        {
            var lines = same.Select(change => change.Line)
                .OrderBy(line => line.Owner, StringComparer.Ordinal)
                .ThenBy(line => line.Part, StringComparer.Ordinal)
                .ThenBy(line => line.Id)
                .ToList();
            var budgets = lines.GroupBy(line => line.Owner)
                .Select(budget => new DepositBudget(budget.Key, budget.First().Id))
                .ToList();
            return new DepositReason(
                lines.Select(line => line.Id).ToList(),
                lines.All(line => line.Part == lines[0].Part) ? lines[0].Title : same.Key.Name,
                budgets.Select(budget => budget.Owner).Where(owner => owner != BudgetView.Joint).ToList(),
                same.Key.Change,
                same.Sum(change => change.PerMonth),
                same.Key.Once,
                budgets.Count == lines.Count
                    ? null
                    : new DepositParts(same.Key.Group, lines.Select(line => line.Part ?? LineNames.NoPart).ToList(),
                        budgets));
        })
        .OrderByDescending(reason => Math.Abs(reason.PerMonth!.Value))
        .ThenBy(reason => reason.Name, StringComparer.Ordinal)
        .ThenBy(reason => reason.LineIds[0]);

    private static DateOnly FirstOf(DateOnly date) => new(date.Year, date.Month, 1);

    private static decimal Left(decimal target, ReserveState state) => Math.Floor(target * 100) / 100 - Cents(state.Balance);

    private static bool Used(long lineId, DateOnly month, DepositBasis before) => before.Payments.Any(payment =>
        payment.Transaction.Date > ReserveDate(before.Date, before.Months)
        && payment.Transaction.Date <= ReserveDate(month, before.Months)
        && payment.Parts.Any(part => part.LineId == lineId && part.Amount < 0));

    private static IEnumerable<DepositReason> IncomeReasons(DateOnly month, IReadOnlyList<Income> incomes,
        DateOnly before)
    {
        var then = Shares.Current(incomes, before).ToDictionary(income => income.Owner, income => income.Amount);
        if (Fractions(incomes, before).SequenceEqual(Fractions(incomes, month)))
        {
            return [];
        }

        var changed = Shares.Current(incomes, month)
            .Where(income => !then.TryGetValue(income.Owner, out var amount) || amount != income.Amount)
            .Select(income => income.Owner)
            .ToList();
        return changed.Count == 0 ? [] : [new DepositReason([], "", changed, DepositChange.Income, null)];
    }

    private static IEnumerable<(string Owner, decimal Fraction)> Fractions(IReadOnlyList<Income> incomes, DateOnly date) =>
        Shares.Divide(0m, incomes, date).Select(share => (share.Owner, share.Fraction));

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
