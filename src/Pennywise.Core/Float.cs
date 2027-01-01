namespace Pennywise.Core;

public enum FloatBasis { SinceLastPayment, DueMonth, NothingKnown, Overdue }

public sealed record FloatLine(long LineId, string Name, decimal Amount, decimal MustStay, DateOnly? LastPaid, DateOnly? Next, FloatBasis Basis);

public static class Float
{
    public static FloatLine For(BudgetLine line, DateOnly? lastPaid, int? dueMonth, DateOnly today,
        HouseholdMonths? household = null)
    {
        var calendar = household ?? HouseholdMonths.Calendar;
        var nothing = new FloatLine(line.Id, line.Title, 0m, 0m, lastPaid, null, FloatBasis.NothingKnown);
        var current = line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue);
        if (line.Kind != LineKind.Bill || today >= line.StoppedFrom || current is null)
        {
            return nothing;
        }

        var rhythm = lastPaid is { } date ? line.On(date)?.Rhythm ?? current.Rhythm : current.Rhythm;
        var months = rhythm.Months;
        var (next, basis) = (lastPaid, dueMonth) switch
        {
            ({ } paid, { } month) when months > 1 && ComesInTheSameMonth(months) => (NextAfter(paid, month, months), FloatBasis.DueMonth),
            ({ } paid, _) => (rhythm.Next(paid), FloatBasis.SinceLastPayment),
            (null, { } month) when months > 0 => (NextInMonth(month, months, today), FloatBasis.DueMonth),
            _ => ((DateOnly?)null, FloatBasis.NothingKnown),
        };
        var byMonth = basis == FloatBasis.DueMonth;
        if ((basis == FloatBasis.SinceLastPayment && today > next)
            || (basis == FloatBasis.DueMonth && today >= next!.Value.AddMonths(1)))
        {
            basis = FloatBasis.Overdue;
        }

        var onNext = line.On(next ?? today);
        var amount = byMonth ? HighestInMonth(line, next!.Value) : onNext?.Amount ?? 0m;
        var monthly = months == 1 && onNext is not { Rhythm.Months: not 1 };
        var since = basis == FloatBasis.DueMonth ? next!.Value.AddMonths(-months) : lastPaid;
        var mustStay = monthly ? 0m
            : months == 0 && next is { } coming
                ? Math.Max(amount, DueThisMonth(line, basis == FloatBasis.Overdue ? today : coming, amount, rhythm, today, calendar))
            : months == 0 || basis is FloatBasis.NothingKnown or FloatBasis.Overdue ? amount
            : amount * Math.Min(SetAsideMonths(since!.Value, next!.Value, byMonth, months, today, calendar), months) / months;

        return new FloatLine(line.Id, line.Title, amount, mustStay, lastPaid, next, basis);
    }

    public static int? OtherMonth(int typed, int monthsBetween, IEnumerable<DateOnly> paid)
    {
        if (monthsBetween != 12)
        {
            return null;
        }

        var years = paid.GroupBy(date => date.Year)
            .OrderByDescending(year => year.Key)
            .Take(2)
            .Select(year => year.Max())
            .ToList();
        return years is [var latest, var before] && latest.Year - before.Year == 1
            && latest.Month == before.Month && latest.Month != typed
                ? latest.Month
                : null;
    }

    internal static decimal DueThisMonth(BudgetLine line, DateOnly due, decimal amount, Rhythm rhythm, DateOnly today,
        HouseholdMonths months)
    {
        var end = months.NextStartAfter(today);
        var total = 0m;
        for (var day = due; day < end; day = rhythm.Next(day))
        {
            total += day == due ? amount : line.On(day)?.Amount ?? 0m;
        }

        return total;
    }

    public static bool NeedsDueMonth(BudgetLine line, DateOnly today) =>
        line.Kind == LineKind.Bill && !(today >= line.StoppedFrom)
        && (line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue))?.Rhythm.Months > 1;

    private static decimal HighestInMonth(BudgetLine line, DateOnly first) =>
        line.Versions
            .Where(version => version.From > first && version.From < first.AddMonths(1) && !(version.From >= line.StoppedFrom))
            .Select(version => version.Amount)
            .Append(line.On(first)?.Amount ?? 0m)
            .Max();

    private static DateOnly NextInMonth(int month, int monthsBetween, DateOnly today)
    {
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var due = new DateOnly(today.Year, month, 1);
        if (due < thisMonth)
        {
            due = due.AddYears(1);
        }

        while (due.AddMonths(-monthsBetween) >= thisMonth)
        {
            due = due.AddMonths(-monthsBetween);
        }

        return due;
    }

    private static bool ComesInTheSameMonth(int monthsBetween) => 12 % monthsBetween == 0 || monthsBetween % 12 == 0;

    private static DateOnly NextAfter(DateOnly paid, int month, int monthsBetween)
    {
        var paidIn = new DateOnly(paid.Year, paid.Month, 1);
        if (monthsBetween >= 12)
        {
            return new[] { -1, 0, 1 }
                .Select(years => new DateOnly(paid.Year + years, month, 1))
                .MinBy(typed => Math.Abs(MonthsFrom(paidIn, typed)))
                .AddMonths(monthsBetween);
        }

        var due = new DateOnly(paid.Year, month, 1);
        while (due > paidIn)
        {
            due = due.AddMonths(-monthsBetween);
        }

        while (due.AddMonths(monthsBetween) <= paidIn)
        {
            due = due.AddMonths(monthsBetween);
        }

        var later = due.AddMonths(monthsBetween);
        var covered = MonthsFrom(paidIn, later) < MonthsFrom(due, paidIn) ? later : due;
        return covered.AddMonths(monthsBetween);
    }

    private static int MonthsFrom(DateOnly first, DateOnly last) =>
        (last.Year - first.Year) * 12 + last.Month - first.Month;

    private static int SetAsideMonths(DateOnly since, DateOnly next, bool byMonth, int months, DateOnly today, HouseholdMonths household)
    {
        if (household.IsCalendar)
        {
            return StartedMonths(since, today);
        }

        // A start moves around weekends, so a period between two payments can hold one start less than it has months.
        // Counted back from the next payment, the bill is full the day before it is due.
        return Math.Max(0, byMonth
            ? HouseholdMonths.Between(since, household.Of(today)) + 1
            : months - HouseholdMonths.Between(household.Of(today), household.Of(next.AddDays(-1))));
    }

    private static int StartedMonths(DateOnly lastPaid, DateOnly today)
    {
        var months = Math.Max(0, (today.Year - lastPaid.Year) * 12 + today.Month - lastPaid.Month);
        return lastPaid.AddMonths(months) < today ? months + 1 : months;
    }
}
