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

    public static decimal FullYear(BudgetLine line, DateOnly today)
    {
        var firstFrom = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
        return Math.Floor(line.PerYear(today >= firstFrom ? today : firstFrom) * 100) / 100;
    }

    private static decimal UpTo(decimal target, decimal balance) => target - balance < DivisionError ? target : balance;
}
