namespace Pennywise.Core;

public sealed record ReserveState(decimal Balance, decimal Target, decimal PerMonth, DateOnly? FullOn, decimal Shortage);

public static class Reserves
{
    private const decimal DivisionError = 0.000001m;

    public static ReserveState On(BudgetLine line, DateOnly start, decimal startBalance, IReadOnlyList<(DateOnly Date, decimal Amount)> spent, DateOnly date,
        HouseholdMonths? months = null)
    {
        var household = months ?? HouseholdMonths.Calendar;
        if (line.Kind != LineKind.Reserve)
        {
            return new ReserveState(0m, 0m, 0m, null, 0m);
        }

        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        var paidOn = spent.GroupBy(payment => payment.Date).ToDictionary(day => day.Key, day => day.Sum(payment => payment.Amount));
        var balance = startBalance;
        var target = 0m;
        var shortage = 0m;
        DateOnly? fullOn = null;
        var day = start;

        do
        {
            var month = household.Of(day);
            var ahead = month > day ? month : day;
            target = line.PerYear(day >= firstFrom ? day : firstFrom);
            if (ahead > day && ahead >= firstFrom)
            {
                target = Math.Max(target, line.PerYear(ahead));
            }

            balance = UpTo(target, balance);

            if (ahead >= firstFrom && day > start && day == household.StartOf(month))
            {
                balance = UpTo(target, balance + line.PerYear(month >= firstFrom ? month : day) / 12);
            }

            if (paidOn.TryGetValue(day, out var paid))
            {
                if (paid > 0)
                {
                    shortage = paid - balance > DivisionError ? paid - balance : 0m;
                }

                balance = UpTo(target, Math.Max(0m, balance - paid));
            }

            fullOn = target > 0 && balance == target ? fullOn ?? day : null;
            day = day.AddDays(1);
        }
        while (day <= date);

        var counts = household.Of(date) is var named && (named > date ? named : date) >= firstFrom;
        var perMonth = fullOn is null && counts ? target / 12 : 0m;
        return new ReserveState(balance, target, perMonth, fullOn, shortage);
    }

    public static ReserveStart StartOf(BudgetLine line, ReserveStart? known,
        IReadOnlyList<(DateOnly Date, decimal Amount)> spent, DateOnly date, HouseholdMonths? months = null)
    {
        if (known is not null)
        {
            return known;
        }

        var start = spent.Select(payment => payment.Date).Append(date).Min();
        var household = months ?? HouseholdMonths.Calendar;
        var from = line.Versions.Min(version => version.From);
        if (from is { Day: 1 } first && household.StartOf(first) < first)
        {
            from = household.StartOf(first);
        }

        var dayBefore = from?.AddDays(-1);
        if (dayBefore < start)
        {
            start = dayBefore.Value;
        }

        var notYet = line.Versions.All(version => version.From is not null) && date < dayBefore;
        return new ReserveStart(start, notYet ? 0m : FullYear(line, DateOnly.MinValue));
    }

    public static IReadOnlyDictionary<long, ReserveState> States(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Payment> payments,
        ILookup<long, ReserveStart> starts, bool unsaidIsFull, DateOnly date,
        HouseholdMonths? months = null)
    {
        var paid = payments.SpentPerLine(date);
        var states = new Dictionary<long, ReserveState>();
        foreach (var line in lines.Where(line => line.PaidFromJoint && line.Kind == LineKind.Reserve))
        {
            var known = starts[line.Id].Where(start => start.Date <= date).MaxBy(start => start.Date);
            if (known is null && !unsaidIsFull)
            {
                continue;
            }

            var spent = paid[line.Id].ToList();
            var start = StartOf(line, known, spent, date, months);
            states.Add(line.Id, On(line, start.Date, start.Amount, spent, date, months));
        }

        return states;
    }

    public static decimal FullYear(BudgetLine line, DateOnly today)
    {
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        return Math.Floor(line.PerYear(today >= firstFrom ? today : firstFrom) * 100) / 100;
    }

    private static decimal UpTo(decimal target, decimal balance) =>
        Math.Round(balance, 2, MidpointRounding.AwayFromZero) >= Math.Floor(target * 100) / 100 ? target : balance;
}
