namespace Pennywise.Core;

public sealed record PaidDeposit(string Person, DateOnly Month, StoredTransaction Payment);

public sealed record DepositCell(
    string Person, DateOnly Month, decimal Should, IReadOnlyList<PaidDeposit> Paid, DateOnly Today, DateOnly Starts)
{
    public decimal Came => Paid.Sum(deposit => deposit.Payment.Transaction.Amount);

    public bool Due => Today > Starts;

    public bool Late => Due && Should > 0 && Came == 0;

    public decimal Difference => Came - Should;

    public bool Differs => (Due || Came > 0) && Math.Abs(Difference) >= DepositLedger.Named;
}

public sealed record DepositTotal(string Person, decimal Should, decimal Came)
{
    public decimal Difference => Came - Should;

    public bool Differs => Math.Abs(Difference) >= DepositLedger.Named;
}

public sealed record StandingOrder(string Person, DateOnly From, decimal Amount, decimal Instead);

public static class DepositLedger
{
    public const decimal Named = 1m;

    public static IReadOnlyList<DepositCell> Year(int year, IReadOnlyList<PaidDeposit> paid,
        Func<DateOnly, IReadOnlyList<Share>> shares, DateOnly today, HouseholdMonths? months = null)
    {
        var household = months ?? HouseholdMonths.Calendar;
        if (paid.Count == 0)
            return [];

        var first = Later(paid.Min(deposit => deposit.Month), new DateOnly(year, 1, 1));
        var latest = Later(paid.Max(deposit => deposit.Month), household.Of(today));
        var cells = new List<DepositCell>();
        for (var month = first; month.Year == year && month <= latest; month = month.AddMonths(1))
        {
            var should = shares(month).ToDictionary(share => share.Owner, share => share.PerMonth);
            var came = paid.Where(deposit => deposit.Month == month).ToList();
            cells.AddRange(should.Keys.Union(came.Select(deposit => deposit.Person))
                .Order(StringComparer.Ordinal)
                .Select(person => new DepositCell(person, month, should.GetValueOrDefault(person),
                    came.Where(deposit => deposit.Person == person)
                        .OrderBy(deposit => deposit.Payment.Transaction.Date).ToList(), today, household.StartOf(month)))
                .Where(cell => cell.Should > 0 || cell.Came > 0));
        }

        return cells;
    }

    public static IReadOnlyList<DepositTotal> Totals(IReadOnlyList<DepositCell> cells) => cells
        .Where(cell => cell.Due || cell.Came > 0)
        .GroupBy(cell => cell.Person)
        .OrderBy(person => person.Key, StringComparer.Ordinal)
        .Select(person => new DepositTotal(person.Key, person.Sum(cell => cell.Should), person.Sum(cell => cell.Came)))
        .ToList();

    public static IReadOnlyList<StandingOrder> StandingOrders(IReadOnlyList<PaidDeposit> paid,
        Func<DateOnly, IReadOnlyList<Share>> shares, DateOnly today, HouseholdMonths? months = null)
    {
        var current = (months ?? HouseholdMonths.Calendar).Of(today);
        var next = current.AddMonths(1);
        var orders = new List<StandingOrder>();
        foreach (var person in paid.GroupBy(deposit => deposit.Person).OrderBy(person => person.Key, StringComparer.Ordinal))
        {
            var last = person.Max(deposit => deposit.Month);
            var before = last.AddMonths(-1);
            if (last >= current && Came(last) < Of(last) - Named && Came(before) > 0
                && Math.Abs(Came(before) - Of(before)) <= Named)
                last = before;

            var amount = Came(last);
            var share = Of(next);
            if (last > next || !Changed(share))
                continue;

            if (share == 0 && (!person.Any(deposit => Of(deposit.Month) > 0) || paid.Max(deposit => deposit.Month) > Later(last.AddMonths(1), Since())))
                continue;

            orders.Add(new StandingOrder(person.Key, Since(), share, amount));

            decimal Of(DateOnly month) => shares(month).FirstOrDefault(share => share.Owner == person.Key)?.PerMonth ?? 0m;
            decimal Came(DateOnly month) => person.Where(deposit => deposit.Month == month).Sum(deposit => deposit.Payment.Transaction.Amount);
            bool Changed(decimal should) => Math.Abs(should - amount) > Named;
            DateOnly Since()
            {
                var from = next;
                while (from.AddMonths(-1) > last && Math.Abs(Of(from.AddMonths(-1)) - share) <= Named)
                    from = from.AddMonths(-1);
                return from;
            }
        }

        return orders;
    }

    private static DateOnly Later(DateOnly one, DateOnly other) => one > other ? one : other;
}
