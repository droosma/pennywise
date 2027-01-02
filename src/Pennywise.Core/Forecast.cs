namespace Pennywise.Core;

public sealed record DepositInput(IReadOnlyDictionary<long, ReserveState> Reserves);

public sealed record ForecastBill(long LineId, string Name, decimal Amount);

public sealed record ForecastMonth(DateOnly Month, decimal In, decimal Out, decimal Balance, decimal MustStay,
    IReadOnlyList<ForecastBill> Bills, IReadOnlyList<ForecastBill> Unscheduled)
{
    public decimal Missing => Math.Max(0m, Math.Round(MustStay - Balance, 2, MidpointRounding.AwayFromZero));
}

public static class Forecasts
{
    private const int Months = 12;

    public static ForecastMonth? Lowest(IReadOnlyList<ForecastMonth> months)
    {
        var tightest = months.MinBy(month => Math.Round(month.Balance - month.MustStay, 2, MidpointRounding.AwayFromZero));
        return tightest is { Missing: > 0 }
            ? tightest
            : months.MinBy(month => Math.Round(month.Balance, 2, MidpointRounding.AwayFromZero));
    }

    public static IReadOnlyList<ForecastMonth> Next12(PotContents pot, IReadOnlyList<BudgetLine> lines, DepositInput deposit,
        DateOnly today)
    {
        if (pot.Balance is not { } counted)
        {
            return [];
        }

        var balance = counted - pot.ToMove;

        var household = pot.Months ?? HouseholdMonths.Calendar;
        var first = household.Of(today);
        var paidIn = new decimal[Months];
        var bills = Enumerable.Range(0, Months).Select(_ => new List<ForecastBill>()).ToArray();
        var unscheduled = new List<ForecastBill>();
        foreach (var bill in pot.BillLines)
        {
            if (bill.Next is not { } next)
            {
                if (bill.MustStay > 0)
                {
                    unscheduled.Add(new ForecastBill(bill.LineId, bill.Name, bill.MustStay));
                }

                continue;
            }

            Schedule(lines.Single(line => line.Id == bill.LineId), bill, next, today, household, paidIn, bills);
        }

        var states = deposit.Reserves.ToDictionary();
        var held = pot.ReserveLines.ToDictionary(reserve => reserve.LineId, reserve => reserve.Held);
        var forecast = new List<ForecastMonth>();
        for (var index = 0; index < Months; index++)
        {
            var month = first.AddMonths(index);
            if (index > 0)
            {
                foreach (var (id, added) in Deposits.Added(lines, states, month))
                {
                    if (held.ContainsKey(id))
                    {
                        var amount = Math.Round(added, 2, MidpointRounding.AwayFromZero);
                        states[id] = states[id] with { Balance = states[id].Balance + amount };
                        held[id] += amount;
                        paidIn[index] += amount;
                    }
                }

                foreach (var line in lines.Where(line => line.Kind == LineKind.Keep && held.ContainsKey(line.Id)
                    && line.On(month) is not null))
                {
                    var amount = Math.Round(line.PerMonth(month), 2, MidpointRounding.AwayFromZero);
                    held[line.Id] += amount;
                    paidIn[index] += amount;
                }

                foreach (var line in lines.Where(line => held.ContainsKey(line.Id) && line.On(month) is null))
                {
                    held[line.Id] = 0m;
                }
            }

            var spent = bills[index].Sum(bill => bill.Amount);
            balance += paidIn[index] - spent;
            forecast.Add(new ForecastMonth(month, paidIn[index], spent, balance,
                pot.Buffer + held.Values.Sum(amount => Math.Max(0m, amount)) + unscheduled.Sum(bill => bill.Amount),
                bills[index].OrderByDescending(bill => bill.Amount).ThenBy(bill => bill.Name, StringComparer.Ordinal).ToList(),
                unscheduled));
        }

        return forecast;
    }

    private static void Schedule(BudgetLine line, FloatLine bill, DateOnly next, DateOnly today, HouseholdMonths household,
        decimal[] paidIn, List<ForecastBill>[] bills)
    {
        var first = household.Of(today);
        var late = bill.Basis == FloatBasis.Overdue;
        var due = late ? today : next;
        var amount = bill.Amount;
        var rhythm = (line.On(due) ?? line.On(today))?.Rhythm ?? Rhythm.Yearly;

        if (rhythm.Weeks > 0)
        {
            var thisMonth = Float.DueThisMonth(line, due, amount, rhythm, today, household);
            if (thisMonth > 0)
            {
                bills[0].Add(new ForecastBill(line.Id, bill.Name, thisMonth));
            }

            for (var index = 1; index < Months; index++)
            {
                var share = UpToCents(line.PerMonth(first.AddMonths(index)));
                if (share > 0)
                {
                    paidIn[index] += share;
                    bills[index].Add(new ForecastBill(line.Id, bill.Name, share));
                }
            }

            return;
        }

        for (var index = 0; index < Months; index++)
        {
            var month = first.AddMonths(index);
            if (index > 0 && line.On(month) is { Rhythm.Months: > 1 })
            {
                paidIn[index] += UpToCents(line.PerMonth(month));
            }

            var dueIn = bill.Basis == FloatBasis.DueMonth ? due : household.Of(due);
            if (rhythm.Months <= 1 || dueIn > month)
            {
                continue;
            }

            if (amount > 0)
            {
                bills[index].Add(new ForecastBill(line.Id, bill.Name, amount));
            }

            due = due.AddMonths(rhythm.Months);
            var version = line.On(due);
            amount = version?.Amount ?? 0m;
            rhythm = version?.Rhythm ?? rhythm;
        }
    }

    private static decimal UpToCents(decimal amount) => Math.Ceiling(amount * 100) / 100;
}
