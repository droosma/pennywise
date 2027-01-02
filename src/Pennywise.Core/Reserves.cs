namespace Pennywise.Core;

public sealed record ReserveState(decimal Balance, decimal Target, decimal PerMonth, DateOnly? FullOn, decimal Shortage,
    decimal Extra = 0m);

public static class Reserves
{
    private const decimal DivisionError = 0.000001m;

    public static ReserveState On(BudgetLine line, DateOnly start, decimal startBalance, IReadOnlyList<(DateOnly Date, decimal Amount)> spent, DateOnly date,
        HouseholdMonths? months = null, IEnumerable<(DateOnly Date, decimal Amount)>? moved = null)
    {
        var household = months ?? HouseholdMonths.Calendar;
        if (!line.SavesUp)
        {
            return new ReserveState(0m, 0m, 0m, null, 0m);
        }

        var keeps = line.Kind == LineKind.Keep;
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        var paidOn = spent.GroupBy(payment => payment.Date).ToDictionary(day => day.Key, day => day.Sum(payment => payment.Amount));
        var movedOn = (moved ?? []).GroupBy(move => move.Date).ToDictionary(day => day.Key, day => day.Sum(move => move.Amount));
        var balance = startBalance;
        var target = 0m;
        var yearly = 0m;
        var shortage = 0m;
        DateOnly? fullOn = null;
        var day = start;

        do
        {
            var month = household.Of(day);
            var ahead = month > day ? month : day;
            var on = day >= firstFrom ? day : firstFrom;
            (target, yearly) = (line.Goal(on), line.PerYear(on));
            if (ahead > day && ahead >= firstFrom)
            {
                (target, yearly) = (Math.Max(target, line.Goal(ahead)), Math.Max(yearly, line.PerYear(ahead)));
            }

            balance = day >= line.StoppedFrom && target == 0 ? 0m : Near(target, balance);

            if (ahead >= firstFrom && day > start && day == household.StartOf(month))
            {
                var added = line.PerYear(month >= firstFrom ? month : day) / 12;
                if (keeps)
                {
                    balance = Near(target, balance + added);
                }
                else if (balance < target)
                {
                    balance = UpTo(target, balance + added);
                }
            }

            if (paidOn.TryGetValue(day, out var paid))
            {
                if (paid > 0 && !keeps)
                {
                    var held = Math.Max(0m, balance);
                    shortage = paid - held > DivisionError ? paid - held : 0m;
                }

                var left = balance - paid;
                if (!keeps)
                {
                    left = Math.Max(Math.Min(0m, balance), left);
                }

                balance = !keeps && left > balance ? Math.Max(balance, UpTo(target, left)) : Near(target, left);
            }

            if (movedOn.TryGetValue(day, out var shifted))
            {
                balance = Near(target, balance + shifted);
            }

            fullOn = target > 0 && balance >= target ? fullOn ?? day : null;
            day = day.AddDays(1);
        }
        while (day <= date);

        var counts = household.Of(date) is var named && (named > date ? named : date) >= firstFrom;
        var perMonth = counts && (keeps || fullOn is null) ? yearly / 12 : 0m;
        var extra = balance <= target
            ? 0m
            : Math.Round(balance, 2, MidpointRounding.AwayFromZero) - Math.Round(target, 2, MidpointRounding.AwayFromZero);
        return new ReserveState(balance, target, perMonth, fullOn, shortage, extra);
    }

    public static DateOnly? EnoughOn(BudgetLine line, ReserveState state, DateOnly date, HouseholdMonths? months = null)
    {
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        var household = months ?? HouseholdMonths.Calendar;
        var month = household.Of(date);
        var left = state.Target - state.Balance;
        var perMonth = line.PerMonth(date >= firstFrom ? date : firstFrom);
        if (left <= DivisionError || perMonth <= 0)
        {
            return null;
        }

        var starts = firstFrom == DateOnly.MinValue ? month : household.Of(firstFrom);
        while (starts < firstFrom && household.StartOf(starts) < firstFrom)
        {
            starts = starts.AddMonths(1);
        }

        var before = starts > month.AddMonths(1) ? starts.AddMonths(-1) : month;
        var count = Math.Ceiling(left / perMonth - DivisionError);
        var most = (DateOnly.MaxValue.Year - before.Year - 1) * 12;
        return before.AddMonths((int)Math.Min(count, most));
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

        if (line.Kind == LineKind.Keep || !line.PaidFromJoint)
        {
            return new ReserveStart(date, 0m);
        }

        var notYet = line.Versions.All(version => version.From is not null) && date < dayBefore;
        return new ReserveStart(start, notYet ? 0m : FullYear(line, DateOnly.MinValue));
    }

    public static IReadOnlyDictionary<long, ReserveState> States(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Payment> payments,
        ILookup<long, ReserveStart> starts, bool unsaidIsFull, DateOnly date,
        HouseholdMonths? months = null, ILookup<long, (DateOnly Date, decimal Amount)>? moved = null)
    {
        var paid = payments.SpentPerLine(date);
        var states = new Dictionary<long, ReserveState>();
        foreach (var line in lines.Where(line => line.SavesUp))
        {
            var known = starts[line.Id].Where(start => start.Date <= date).MaxBy(start => start.Date)
                ?? (line.PaidFromJoint ? null : starts[line.Id].MinBy(start => start.Date));
            if (known is null && (!unsaidIsFull || !line.PaidFromJoint || line.Kind == LineKind.Keep))
            {
                continue;
            }

            var spent = paid[line.Id].ToList();
            var shifts = moved?[line.Id].Where(move => move.Date <= date).ToList() ?? [];
            var start = StartOf(line, known, [.. spent, .. shifts], date, months);
            states.Add(line.Id, On(line, start.Date, start.Amount, spent, date, months, shifts));
        }

        return states;
    }

    public static decimal StartFor(BudgetLine line, decimal there, decimal paidThatDay, DateOnly date) =>
        paidThatDay < 0 && line.Kind != LineKind.Keep && there > FullYear(line, date) ? there : there + paidThatDay;

    public static decimal? NeverBelow(BudgetLine line, decimal there, IReadOnlyList<(DateOnly Date, decimal Amount)> spent,
        IEnumerable<(DateOnly Date, decimal Amount)> moved, DateOnly today, HouseholdMonths? months = null)
    {
        var since = today.AddMonths(-12);
        if (line.Kind != LineKind.Keep || line.On(today)?.Rhythm.Months != 1 || !spent.Any(payment => payment.Date <= since))
        {
            return null;
        }

        var household = months ?? HouseholdMonths.Calendar;
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        var changes = moved.Concat(spent.Select(payment => (payment.Date, Amount: -payment.Amount)))
            .GroupBy(change => change.Date)
            .ToDictionary(day => day.Key, day => day.Sum(change => change.Amount));
        var balance = there;
        var lowest = there;
        for (var day = today; day > since; day = day.AddDays(-1))
        {
            var month = household.Of(day);
            var added = day == household.StartOf(month) ? line.PerYear(month >= firstFrom ? month : firstFrom) / 12 : 0m;
            balance -= added + changes.GetValueOrDefault(day);
            lowest = Math.Min(lowest, balance);
        }

        lowest = Math.Floor(lowest * 100) / 100;
        return lowest > 0 ? lowest : null;
    }

    public static decimal FullYear(BudgetLine line, DateOnly today)
    {
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        return Math.Floor(line.Goal(today >= firstFrom ? today : firstFrom) * 100) / 100;
    }

    private static decimal Near(decimal target, decimal balance) => balance > target ? balance : UpTo(target, balance);

    private static decimal UpTo(decimal target, decimal balance) =>
        Math.Round(balance, 2, MidpointRounding.AwayFromZero) >= Math.Floor(target * 100) / 100 ? target : balance;
}
