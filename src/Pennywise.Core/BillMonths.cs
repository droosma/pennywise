namespace Pennywise.Core;

public sealed record BillMonth(int Months, int? Typed, DateOnly? Next, int? Other)
{
    public bool Asks => Next is null;
}

public sealed class BillMonths(IReadOnlyDictionary<long, int> typed, IReadOnlyList<Payment> payments, DateOnly today)
{
    private readonly ILookup<long, (DateOnly Date, decimal Amount)> _paid = payments.SpentPerLine(today);

    public BillMonth? Of(BudgetLine line)
    {
        if (!Float.NeedsDueMonth(line, today))
            return null;

        var months = (line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue))!.Rhythm.Months;
        var dates = _paid[line.Id].Where(part => part.Amount > 0).Select(part => part.Date).ToList();
        int? month = typed.TryGetValue(line.Id, out var known) ? known : null;
        var next = Float.For(line, dates.Select(date => (DateOnly?)date).Max(), month, today).Next;
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        while (next < thisMonth)
            next = next.Value.AddMonths(months);

        return new BillMonth(months, month, next, month is { } chosen ? Float.OtherMonth(chosen, months, dates) : null);
    }
}
