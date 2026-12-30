namespace Pennywise.Core.Tests;

public class DepositTests
{
    private static readonly BudgetLine Rent = Line(1, "Rent", LineKind.Bill, 900, Rhythm.Monthly);
    private static readonly BudgetLine Pests = Line(2, "Pest control", LineKind.Reserve, 200, Rhythm.Yearly);
    private static readonly IReadOnlyList<Income> Incomes = [new("Robin", 3000, null), new("Sam", 2000, null)];

    [Fact]
    public void A_reserve_that_becomes_full_lowers_the_next_month_and_says_why()
    {
        var (june, july) = Months(6, [Rent, Pests], Incomes, []);

        Assert.Equal((916.67m, 900m), (june.Total, july.Total));
        Assert.Equal(["Pest control is full: € 16,67 less"], july.Reasons);
    }

    [Fact]
    public void A_full_reserve_that_is_used_counts_again_the_month_after_and_says_why()
    {
        var (october, november) = Months(10, [Rent, Pests], Incomes, [Paid(new(2027, 10, 10), 50)]);

        Assert.Equal((900m, 916.67m), (october.Total, november.Total));
        Assert.Equal(["Pest control was used: € 16,67 more"], november.Reasons);
    }

    [Fact]
    public void A_higher_amount_of_a_full_reserve_is_not_called_use()
    {
        var higher = Pests with
        {
            Versions = [.. Pests.Versions, new(400, Rhythm.Yearly, new DateOnly(2027, 11, 1))],
        };

        var (_, november) = Months(10, [higher], Incomes, []);

        Assert.Equal(["Pest control is not full any more: € 33,33 more"], november.Reasons);
    }

    [Fact]
    public void A_new_income_changes_the_shares_and_not_the_total_and_says_why()
    {
        IReadOnlyList<Income> incomes = [.. Incomes, new("Sam", 3000, new DateOnly(2027, 7, 1))];

        var (june, july) = Months(6, [Rent], incomes, []);

        Assert.Equal(june.Total, july.Total);
        Assert.Equal([540m, 360m], june.Shares.Select(share => share.PerMonth));
        Assert.Equal([450m, 450m], july.Shares.Select(share => share.PerMonth));
        Assert.Equal(["The income of Sam changes, so the shares change"], july.Reasons);
    }

    [Fact]
    public void Lines_that_start_stop_and_change_are_named()
    {
        var first = new DateOnly(2027, 7, 1);
        var rent = Rent with { Versions = [.. Rent.Versions, new(950, Rhythm.Monthly, first)] };
        var old = Line(3, "Old", LineKind.Bill, 10, Rhythm.Monthly) with { StoppedFrom = first };
        var added = Line(4, "New", LineKind.Bill, 20, Rhythm.Monthly) with { Versions = [new(20, Rhythm.Monthly, first)] };

        var (_, july) = Months(6, [rent, old, added], Incomes, []);

        Assert.Equal(["New starts: € 20,00 more", "Old stops: € 10,00 less", "Rent has a new amount: € 50,00 more"],
            july.Reasons);
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(100.00)]
    [InlineData(916.67)]
    public void The_shares_add_up_to_the_total(double amount)
    {
        var deposit = Deposits.For(new(2027, 6, 1), [Line(1, "Rent", LineKind.Bill, (decimal)amount, Rhythm.Monthly)],
            new Dictionary<long, ReserveState>(), [new("Kim", 1, null), new("Robin", 1, null), new("Sam", 1, null)]);

        Assert.Equal(deposit.Total, deposit.Shares.Sum(share => share.PerMonth));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 16.67)]
    public void A_reserve_that_nobody_said_anything_about_counts_as_the_pot_shows_it(bool unsaidIsFull, double total)
    {
        var reserves = Reserves.States([Pests], [], Starts(), unsaidIsFull, new(2027, 5, 31));

        Assert.Equal((decimal)total, Deposits.For(new(2027, 6, 1), [Pests], reserves, Incomes).Total);
    }

    [Theory]
    [InlineData(false, null, 200, 916.67, 900)]
    [InlineData(true, null, 100, 900, 916.67)]
    [InlineData(true, 100.0, 200, 916.67, 900)]
    [InlineData(true, 200.0, 100, 900, 916.67)]
    public void A_typed_amount_leaves_this_month_alone_and_counts_from_the_next(bool unsaidIsFull, double? earlier,
        double typed, double june, double july)
    {
        var starts = new List<ReserveStart>();
        if (earlier is { } amount)
        {
            starts.Add(new(new(2027, 5, 15), (decimal)amount));
        }

        var before = Month(6, unsaidIsFull, [.. starts]);
        starts.Add(new(new(2027, 6, 15), (decimal)typed));

        Assert.Equal(before.Total, Month(6, unsaidIsFull, [.. starts]).Total);
        Assert.Equal(((decimal)june, (decimal)july), (before.Total, Month(7, unsaidIsFull, [.. starts]).Total));
    }

    [Fact]
    public void A_lower_typed_amount_of_a_full_reserve_is_not_called_use()
    {
        var starts = Starts(new ReserveStart(new(2027, 6, 15), 100));
        var before = Reserves.States([Pests], [], starts, true, Deposits.ReserveDate(new(2027, 6, 20)));
        var after = Reserves.States([Pests], [], starts, true, Deposits.ReserveDate(new(2027, 7, 1)));

        var july = Deposits.For(new(2027, 7, 1), [Pests], after, Incomes, new DepositBasis(new(2027, 6, 20), before, []));

        Assert.Equal(["Pest control is not full any more: € 16,67 more"], july.Reasons);
    }

    [Fact]
    public void A_new_reserve_with_a_start_date_counts_until_twelve_deposits_filled_it()
    {
        var first = new DateOnly(2027, 1, 1);
        var line = Pests with { Versions = [new(200, Rhythm.Yearly, first)] };

        decimal Total(int month) => Deposits.For(first.AddMonths(month), [line],
            Reserves.States([line], [], Starts(), true, Deposits.ReserveDate(first.AddMonths(month))), Incomes).Total;
        decimal Held(int month) =>
            Reserves.States([line], [], Starts(), true, first.AddMonths(month))[line.Id].Balance;

        Assert.All(Enumerable.Range(0, 12), month => Assert.Equal(16.67m, Total(month)));
        Assert.Equal(0m, Total(12));
        Assert.Equal((16.67m, 33.33m), (Math.Round(Held(0), 2), Math.Round(Held(1), 2)));
    }

    private static DepositMonth Month(int month, bool unsaidIsFull, ReserveStart[] starts)
    {
        var date = new DateOnly(2027, month, 1);
        var reserves = Reserves.States([Pests], [], Starts(starts), unsaidIsFull, Deposits.ReserveDate(date));
        return Deposits.For(date, [Rent, Pests], reserves, Incomes);
    }

    private static ILookup<long, ReserveStart> Starts(params ReserveStart[] starts) => starts.ToLookup(_ => 2L);

    private static (DepositMonth Now, DepositMonth Next) Months(int month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyList<Income> incomes, IReadOnlyList<Payment> payments)
    {
        var starts = Starts(new ReserveStart(new(2027, 5, 15), 183.34m));
        var now = new DateOnly(2027, month, 20);
        var next = new DateOnly(2027, month + 1, 1);
        var before = Reserves.States(lines, payments, starts, false, Deposits.ReserveDate(now));
        var after = Reserves.States(lines, payments, starts, false, Deposits.ReserveDate(next));

        return (Deposits.For(now, lines, before, incomes),
            Deposits.For(next, lines, after, incomes, new DepositBasis(now, before, payments)));
    }

    private static BudgetLine Line(long id, string name, LineKind kind, decimal amount, Rhythm rhythm) =>
        new(id, "joint", "Home", name, null, kind, [new AmountVersion(amount, rhythm, null)], null);

    private static Payment Paid(DateOnly date, decimal amount) => new(1, 1,
        new BankTransaction("NL00TEST0123456789", "ref", date, -amount, "NL00TEST0000000001", "Sample shop", "Transfer",
            "Sample", null, null),
        [new PlacedPart(-amount, 2, null, null, null, null)]);
}
