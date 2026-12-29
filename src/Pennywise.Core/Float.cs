namespace Pennywise.Core;

public enum FloatBasis { SinceLastPayment, DueMonth, NothingKnown, Overdue }

public sealed record FloatLine(long LineId, decimal MustStay, DateOnly? LastPaid, DateOnly? Next, FloatBasis Basis);

public static class Float
{
    public static FloatLine For(BudgetLine line, DateOnly? lastPaid, int? dueMonth, DateOnly today)
    {
        var nothing = new FloatLine(line.Id, 0m, lastPaid, null, FloatBasis.NothingKnown);
        var current = line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue);
        if (line.Kind != LineKind.Bill || today >= line.StoppedFrom || current is null)
        {
            return nothing;
        }

        var months = current.Rhythm.Months;
        var (next, basis) = (lastPaid, dueMonth) switch
        {
            ({ } paid, _) => (current.Rhythm.Next(paid), FloatBasis.SinceLastPayment),
            (null, { } month) when months > 0 => (NextInMonth(month, months, today), FloatBasis.DueMonth),
            _ => ((DateOnly?)null, FloatBasis.NothingKnown),
        };
        if (basis == FloatBasis.SinceLastPayment && today > next)
        {
            basis = FloatBasis.Overdue;
        }

        var amount = line.On(next ?? today)?.Amount ?? 0m;
        var mustStay = months == 1 ? 0m
            : months == 0 || basis is FloatBasis.NothingKnown or FloatBasis.Overdue ? amount
            : amount * Math.Min(StartedMonths(lastPaid ?? next!.Value.AddMonths(-months), today), months) / months;

        return new FloatLine(line.Id, mustStay, lastPaid, next, basis);
    }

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

    private static int StartedMonths(DateOnly lastPaid, DateOnly today)
    {
        var months = Math.Max(0, (today.Year - lastPaid.Year) * 12 + today.Month - lastPaid.Month);
        return lastPaid.AddMonths(months) < today ? months + 1 : months;
    }
}
