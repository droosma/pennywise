namespace Pennywise.Core.Tests;

public class TwoYearTests
{
    private const decimal Buffer = 250;
    private static readonly DateOnly Start = new(2026, 12, 31);
    private static readonly Account Account = new(1, "NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");

    [Fact]
    public void Two_years_of_monthly_deposits_pay_every_bill_and_leave_the_reserves_whole()
    {
        BudgetLine[] lines =
        [
            Line(1, "Taxes", LineKind.Bill, 780),
            new(2, "joint", "Home", "Car", null, LineKind.Bill,
                [new(600, Rhythm.Yearly, null), new(660, Rhythm.Yearly, new(2028, 1, 1))], null),
            Line(3, "Water", LineKind.Bill, 90, Rhythm.EveryMonths(3)),
            Line(4, "Dog food", LineKind.Bill, 52, Rhythm.EveryWeeks(4)),
            Line(5, "Rent", LineKind.Bill, 1000, Rhythm.Monthly),
            Line(6, "Pest control", LineKind.Reserve, 120),
            Line(7, "Repairs", LineKind.Reserve, 600),
        ];
        var lastPaid = new Dictionary<long, DateOnly>
        {
            [1] = new(2026, 2, 25), [2] = new(2026, 3, 15), [3] = new(2026, 11, 20), [4] = new(2026, 12, 20),
        };
        var uses = new Dictionary<DateOnly, (long Line, decimal Amount)>
        {
            [new(2027, 5, 10)] = (6, 90),
            [new(2027, 10, 10)] = (7, 250),
            [new(2028, 3, 3)] = (6, 120),
            [new(2028, 6, 6)] = (7, 700),
        };
        var payments = lastPaid
            .Select(last => Paid(last.Key, last.Value, lines.Single(line => line.Id == last.Key).On(last.Value)!.Amount))
            .ToList();
        var starts = new Dictionary<long, ReserveStart> { [6] = new(Start, 120), [7] = new(Start, 600) };
        PotContents Pot(decimal? balance, DateOnly day) => Pots.Contents(new PotInput(Account,
            balance is { } amount ? CountedBalance.Typed(new Balance(1, day, amount, "user")) : null, Buffer, lines, payments,
            new Dictionary<long, int>(), starts, 0), day);
        var balance = Pot(null, Start).MustStay;
        Assert.Equal(2297m, balance);
        var lowest = decimal.MaxValue;

        for (var day = Start.AddDays(1); day <= new DateOnly(2028, 12, 31); day = day.AddDays(1))
        {
            if (day.Day == 1)
            {
                var states = Reserves.States(lines, payments, starts.ToLookup(start => start.Key, start => start.Value), true,
                    Deposits.ReserveDate(day));
                balance += Deposits.For(day, lines, states, []).Total - 1000;
            }

            foreach (var (id, paid) in lastPaid.ToList())
            {
                var line = lines.Single(line => line.Id == id);
                if (line.On(paid)!.Rhythm.Next(paid) == day)
                {
                    payments.Add(Paid(id, day, line.On(day)!.Amount));
                    lastPaid[id] = day;
                    balance -= line.On(day)!.Amount;
                }
            }

            if (uses.TryGetValue(day, out var use))
            {
                payments.Add(Paid(use.Line, day, use.Amount));
                balance -= use.Amount;
            }

            var pot = Pot(balance, day);
            Assert.True(balance >= pot.ReservesHeld, $"{day}: {balance} does not hold the reserves of {pot.ReservesHeld}");
            Assert.Equal(balance, pot.Bills + pot.ReservesHeld + pot.Buffer + pot.NoPurpose);
            lowest = Math.Min(lowest, pot.NoPurpose!.Value);
        }

        Assert.InRange(lowest, -Buffer, 0m);
        var end = Pot(balance, new(2028, 12, 31));
        Assert.Equal((1871.72m, 1377m, 390m), (balance, end.Bills, end.ReservesHeld));
    }

    private static BudgetLine Line(long id, string name, LineKind kind, decimal amount, Rhythm? rhythm = null) =>
        new(id, "joint", "Home", name, null, kind, [new AmountVersion(amount, rhythm ?? Rhythm.Yearly, null)], null);

    private static Payment Paid(long line, DateOnly date, decimal amount) => new(
        date.DayNumber * 100L + line, 1,
        new BankTransaction(Account.Number, $"{line}-{date:yyyyMMdd}", date, -amount, "NL00TEST0000000001", "Sample shop",
            "Transfer", "Sample", null, null),
        [new PlacedPart(-amount, line, null, null, "user", null)]);
}
