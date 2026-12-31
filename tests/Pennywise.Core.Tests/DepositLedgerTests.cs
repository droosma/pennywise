namespace Pennywise.Core.Tests;

public sealed class DepositLedgerTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    [Fact]
    public void A_missing_month_is_late_and_the_total_of_the_year_counts_it()
    {
        var paid = Enumerable.Range(1, 12).Where(month => month != 4).Select(month => Paid(month, 1200)).ToList();

        var cells = DepositLedger.Year(2026, paid, Always(1200), Today);

        var missing = Assert.Single(cells, cell => cell.Late);
        Assert.Equal(new DateOnly(2026, 4, 1), missing.Month);
        Assert.Equal(new DepositTotal("Kim", 14400, 13200), Assert.Single(DepositLedger.Totals(cells)));
    }

    [Theory]
    [InlineData("1199.60", false)]
    [InlineData("1150", true)]
    public void A_difference_of_less_than_a_euro_is_not_named(string came, bool named)
    {
        var amount = decimal.Parse(came, System.Globalization.CultureInfo.InvariantCulture);

        var cell = Assert.Single(DepositLedger.Year(2026, [Paid(12, amount)], Always(1200), Today));

        Assert.Equal(named, cell.Differs);
        Assert.Equal(amount - 1200, cell.Difference);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void A_deposit_is_late_after_the_first_day_of_its_month(int day, bool late)
    {
        var cells = DepositLedger.Year(2026, [Paid(11, 1200)], Always(1200), new DateOnly(2026, 12, day));

        Assert.Equal(late, cells.Single(cell => cell.Month.Month == 12).Late);
    }

    [Theory]
    [InlineData("1199.00", false)]
    [InlineData("1198.99", true)]
    [InlineData("1350", true)]
    public void The_standing_order_changes_when_the_next_share_differs_by_more_than_a_euro(string deposited, bool changes)
    {
        var amount = decimal.Parse(deposited, System.Globalization.CultureInfo.InvariantCulture);

        var orders = DepositLedger.StandingOrders([Paid(12, amount)], Always(1200), Today);

        Assert.Equal(changes ? 1 : 0, orders.Count);
    }

    [Fact]
    public void The_standing_order_changes_from_the_first_month_with_the_new_share_until_it_has_come_in()
    {
        Func<DateOnly, IReadOnlyList<Share>> shares = month => [new Share("Kim", 1, month.Month >= 7 ? 1350 : 1200)];
        var today = new DateOnly(2026, 8, 10);

        var order = Assert.Single(DepositLedger.StandingOrders([Paid(5, 1200)], shares, today));

        Assert.Equal(new StandingOrder("Kim", new DateOnly(2026, 7, 1), 1350, 1200), order);
        Assert.Empty(DepositLedger.StandingOrders([Paid(5, 1200), Paid(8, 1350)], shares, today));
    }

    [Fact]
    public void A_low_deposit_before_a_change_does_not_move_the_month_of_the_change()
    {
        Func<DateOnly, IReadOnlyList<Share>> shares = month => [new Share("Kim", 1, month.Year == 2027 ? 900 : 800)];

        var order = Assert.Single(DepositLedger.StandingOrders([Paid(10, 750)], shares, Today));

        Assert.Equal(new StandingOrder("Kim", new DateOnly(2027, 1, 1), 900, 750), order);
    }

    [Fact]
    public void Two_parts_in_one_month_count_together_and_money_of_somebody_without_a_share_is_shown()
    {
        var cells = DepositLedger.Year(2026, [Paid(12, 600), Paid(12, 600), Paid(12, 50, "Noor")], Always(1200), Today);

        Assert.Equal(1200, cells.Single(cell => cell.Person == "Kim").Came);
        Assert.Equal(50, cells.Single(cell => cell.Person == "Noor").Difference);
    }

    [Fact]
    public void A_share_that_drops_to_zero_stops_the_standing_order_until_the_deposits_have_stopped()
    {
        Func<DateOnly, IReadOnlyList<Share>> shares = month =>
            [new Share("Kim", 1, month.Month >= 7 ? 0 : 600), new Share("Robin", 1, 400)];
        var today = new DateOnly(2026, 8, 10);
        var stop = new StandingOrder("Kim", new DateOnly(2026, 7, 1), 0, 600);

        Assert.Equal(stop, Assert.Single(DepositLedger.StandingOrders([Paid(6, 600)], shares, today)));
        Assert.Equal(stop with { From = new DateOnly(2026, 9, 1) },
            Assert.Single(DepositLedger.StandingOrders([Paid(6, 600), Paid(8, 600)], shares, today)));
        Assert.Empty(DepositLedger.StandingOrders([Paid(6, 600), Paid(8, 400, "Robin")], shares, today));
    }

    [Fact]
    public void Somebody_who_never_had_a_share_has_no_standing_order_to_stop()
    {
        Assert.Empty(DepositLedger.StandingOrders([Paid(12, 50, "Noor")], Always(1200), Today));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(1)]
    public void The_first_of_two_parts_does_not_change_the_standing_order(int month)
    {
        var second = Paid(month, 600) with { Month = new DateOnly(month == 1 ? 2027 : 2026, month, 1) };

        var orders = DepositLedger.StandingOrders([Paid(month == 1 ? 12 : 11, 1200), second], Always(1200), Today);

        Assert.Empty(orders);
    }

    [Fact]
    public void A_first_month_that_is_partly_in_is_not_compared_with_an_empty_month_before()
    {
        Func<DateOnly, IReadOnlyList<Share>> shares =
            month => month >= new DateOnly(2026, 12, 1) ? [new Share("Kim", 1, 1200)] : [];

        var order = Assert.Single(DepositLedger.StandingOrders([Paid(12, 600)], shares, Today));

        Assert.Equal(new StandingOrder("Kim", new DateOnly(2027, 1, 1), 1200, 600), order);
    }

    private static Func<DateOnly, IReadOnlyList<Share>> Always(decimal perMonth) => _ => [new Share("Kim", 1, perMonth)];

    private static PaidDeposit Paid(int month, decimal amount, string person = "Kim") => new(
        person, new DateOnly(2026, month, 1), new StoredTransaction(month, 1,
            new BankTransaction("NL00TEST0123456789", $"ref-{month}-{amount}", new DateOnly(2026, month, 1), amount,
                "NL00TEST0000000002", person, "Transfer", "", null, null)));
}
