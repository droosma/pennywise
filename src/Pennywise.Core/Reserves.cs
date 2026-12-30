namespace Pennywise.Core;

public sealed record ReserveState(decimal Balance, decimal Target, decimal PerMonth, DateOnly? FullOn, decimal Shortage);

public static class Reserves
{
    private const decimal DivisionError = 0.000001m;

    public static ReserveState On(BudgetLine line, DateOnly start, decimal startBalance, IReadOnlyList<(DateOnly Date, decimal Amount)> spent, DateOnly date)
    {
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
            var started = day >= firstFrom;
            target = line.PerYear(started ? day : firstFrom);
            balance = Math.Min(balance, target);

            if (started && day > start && day.Day == 1)
            {
                balance = UpTo(target, balance + target / 12);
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

        var perMonth = fullOn is null && date >= firstFrom ? target / 12 : 0m;
        return new ReserveState(balance, target, perMonth, fullOn, shortage);
    }

    public static ReserveStart StartOf(BudgetLine line, ReserveStart? known,
        IReadOnlyList<(DateOnly Date, decimal Amount)> spent, DateOnly date)
    {
        var firstSpent = spent.Count == 0 ? date : spent.Min(payment => payment.Date);
        if (known is not null)
        {
            return known;
        }

        if (Begins(line) is not { } begins)
        {
            return new ReserveStart(firstSpent, line.On(date) is null ? 0m : FullYear(line, firstSpent));
        }

        var dayBefore = begins.AddDays(-1);
        return new ReserveStart(firstSpent < dayBefore ? firstSpent : dayBefore, 0m);
    }

    public static DateOnly? Begins(BudgetLine line) =>
        line.Versions.Any(version => version.From is null) ? null : line.Versions.Min(version => version.From);

    public static IReadOnlyDictionary<long, ReserveState> States(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Payment> payments,
        ILookup<long, ReserveStart> starts, bool unsaidIsFull, DateOnly date)
    {
        var paid = payments
            .Where(payment => payment.Transaction.Date <= date)
            .SelectMany(payment => payment.Parts
                .Where(part => part.LineId is not null)
                .Select(part => (LineId: part.LineId!.Value, payment.Transaction.Date, Amount: -part.Amount)))
            .ToLookup(part => part.LineId);
        var states = new Dictionary<long, ReserveState>();
        foreach (var line in lines.Where(line => line.Owner == BudgetView.Joint && line.Kind == LineKind.Reserve))
        {
            var known = starts[line.Id].Where(start => start.Date <= date).MaxBy(start => start.Date);
            if (known is null && !unsaidIsFull)
            {
                continue;
            }

            var spent = paid[line.Id].Select(part => (part.Date, part.Amount)).ToList();
            var start = StartOf(line, known, spent, date);
            states.Add(line.Id, On(line, start.Date, start.Amount, spent, date));
        }

        return states;
    }

    public static decimal FullYear(BudgetLine line, DateOnly today)
    {
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        return Math.Floor(line.PerYear(today >= firstFrom ? today : firstFrom) * 100) / 100;
    }

    private static decimal UpTo(decimal target, decimal balance) => target - balance < DivisionError ? target : balance;
}
