namespace Pennywise.Core;

public sealed record LineCosts(decimal Paid, decimal CameBack, decimal Budget, DateOnly From, DateOnly Until)
{
    public decimal OwnCosts => Paid - CameBack + (Kind == LineKind.Saving || WentBack == 0m ? 0m : (PutAside ?? 0m) - WentBack);

    public decimal WentBack { get; init; }

    public decimal? PutAside { get; init; }

    public LineKind Kind { get; init; }

    public static bool IsCost(LineKind kind) => kind != LineKind.Refund;

    public static LineCosts? Of(PaymentList list, BudgetLine line, DateOnly? from, DateOnly? until, DateOnly today)
    {
        if (!IsCost(line.Kind))
            return null;

        var parts = list.Rows.SelectMany(row => row.Parts).Where(part => part.LineId == line.Id).ToList();
        var wentBack = parts.Where(part => part.WentBack).Sum(part => part.Amount);
        parts = parts.Where(part => !part.WentBack).ToList();
        var apart = line.Kind == LineKind.Saving || wentBack != 0m;
        var aside = apart ? parts.Where(part => part.OtherAccountId is not null).ToList() : [];
        var amounts = parts.Where(part => !apart || part.OtherAccountId is null).Select(part => part.Amount).ToList();
        var dates = list.Rows.Select(row => row.Payment.Transaction.Date).Append(today).ToList();
        var start = from ?? FirstOfMonth(dates.Min());
        var end = until ?? FirstOfMonth(dates.Max()).AddMonths(1).AddDays(-1);

        return new LineCosts(
            -amounts.Where(amount => amount < 0).Sum(), amounts.Where(amount => amount > 0).Sum(),
            BudgetOver(line, start, end), start, end)
        {
            Kind = line.Kind,
            WentBack = wentBack,
            PutAside = aside.Count > 0 ? -aside.Sum(part => part.Amount) : null,
        };
    }

    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    private static decimal BudgetOver(BudgetLine line, DateOnly from, DateOnly until)
    {
        var changes = line.Versions.Select(version => version.From).Append(line.StoppedFrom).OfType<DateOnly>()
            .Select(date => date.DayNumber).ToList();
        var total = 0m;
        for (var start = from.DayNumber; start <= until.DayNumber;)
        {
            var day = DateOnly.FromDayNumber(start);
            var days = DateTime.DaysInMonth(day.Year, day.Month);
            var end = changes.Where(change => change > start).Select(change => change - 1)
                .Append(start + days - day.Day)
                .Append(until.DayNumber)
                .Min();
            total += line.PerYear(day) * (end - start + 1) / days / 12;
            start = end + 1;
        }

        return total;
    }
}
