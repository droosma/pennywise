namespace Pennywise.Core;

public enum FloatBasis { SinceLastPayment, DueMonth, NothingKnown, Overdue }

public sealed record FloatLine(long LineId, string Name, decimal Amount, decimal MustStay, DateOnly? LastPaid, DateOnly? Next, FloatBasis Basis);

public static class Float
{
    public static FloatLine For(BudgetLine line, DateOnly? lastPaid, int? dueMonth, DateOnly today)
    {
        var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
        var nothing = new FloatLine(line.Id, name, 0m, 0m, lastPaid, null, FloatBasis.NothingKnown);
        var current = line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue);
        if (line.Kind != LineKind.Bill || today >= line.StoppedFrom || current is null)
        {
            return nothing;
        }

        var rhythm = lastPaid is { } date ? line.On(date)?.Rhythm ?? current.Rhythm : current.Rhythm;
        var months = rhythm.Months;
        var (next, basis) = (lastPaid, dueMonth) switch
        {
            ({ } paid, _) => (rhythm.Next(paid), FloatBasis.SinceLastPayment),
            (null, { } month) when months > 0 => (NextInMonth(month, months, today), FloatBasis.DueMonth),
            _ => ((DateOnly?)null, FloatBasis.NothingKnown),
        };
        if (basis == FloatBasis.SinceLastPayment && today > next)
        {
            basis = FloatBasis.Overdue;
        }

        var onNext = line.On(next ?? today);
        var amount = basis == FloatBasis.DueMonth ? HighestInMonth(line, next!.Value) : onNext?.Amount ?? 0m;
        var monthly = months == 1 && onNext is not { Rhythm.Months: not 1 };
        var mustStay = monthly ? 0m
            : months == 0 && next is { } coming
                ? Math.Max(amount, DueThisMonth(line, basis == FloatBasis.Overdue ? today : coming, amount, rhythm, today))
            : months == 0 || basis is FloatBasis.NothingKnown or FloatBasis.Overdue ? amount
            : amount * Math.Min(StartedMonths(lastPaid ?? next!.Value.AddMonths(-months), today), months) / months;

        return new FloatLine(line.Id, name, amount, mustStay, lastPaid, next, basis);
    }

    internal static decimal DueThisMonth(BudgetLine line, DateOnly due, decimal amount, Rhythm rhythm, DateOnly today)
    {
        var end = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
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

    private static int StartedMonths(DateOnly lastPaid, DateOnly today)
    {
        var months = Math.Max(0, (today.Year - lastPaid.Year) * 12 + today.Month - lastPaid.Month);
        return lastPaid.AddMonths(months) < today ? months + 1 : months;
    }
}
