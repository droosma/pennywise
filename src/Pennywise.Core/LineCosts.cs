namespace Pennywise.Core;

public sealed record LineCosts(decimal Paid, decimal CameBack, decimal Budget, DateOnly From, DateOnly Until)
{
    public decimal OwnCosts => Paid - CameBack;

    public LineKind Kind { get; init; }

    public static bool IsCost(LineKind kind) => kind != LineKind.Refund;

    public static LineCosts? Of(PaymentList list, BudgetLine line, DateOnly? from, DateOnly? until, DateOnly today)
    {
        if (!IsCost(line.Kind))
            return null;

        var amounts = list.Rows.SelectMany(row => row.Parts).Where(part => part.LineId == line.Id)
            .Select(part => part.Amount).ToList();
        var dates = list.Rows.Select(row => row.Payment.Transaction.Date).Append(today).ToList();
        var start = from ?? FirstOfMonth(dates.Min());
        var end = until ?? FirstOfMonth(dates.Max()).AddMonths(1).AddDays(-1);

        return new LineCosts(
            -amounts.Where(amount => amount < 0).Sum(), amounts.Where(amount => amount > 0).Sum(),
            BudgetOver(line, start, end), start, end) { Kind = line.Kind };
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
