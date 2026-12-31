namespace Pennywise.Core.Tests;

public sealed class LineCostsTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    private static readonly BudgetLine Power = Line(LineKind.Bill, new AmountVersion(100, Rhythm.Monthly, null));

    [Fact]
    public void Own_costs_are_what_was_paid_minus_what_came_back()
    {
        var costs = Of(Power, Paid("2026-03-01", -1000), Paid("2026-05-01", 400))!;

        Assert.Equal((1000m, 400m, 600m), (costs.Paid, costs.CameBack, costs.OwnCosts));
    }

    [Fact]
    public void More_that_came_back_than_was_paid_gives_negative_own_costs()
    {
        var costs = Of(Power, Paid("2026-03-01", -100), Paid("2026-05-01", 150))!;

        Assert.Equal(-50m, costs.OwnCosts);
    }

    [Fact]
    public void Only_the_part_of_a_split_payment_on_the_line_counts()
    {
        var split = new Payment(1, 1, Transaction(new(2026, 3, 1), -90),
            [new PlacedPart(-30, 1, null, null, "user", null), new PlacedPart(-60, 2, null, null, "user", null)]);

        var costs = LineCosts.Of(PaymentList.Of([split], new PaymentFilter(1)), Power, null, null, Today)!;

        Assert.Equal((30m, 0m), (costs.Paid, costs.CameBack));
    }

    [Theory]
    [InlineData("2026-01-01", "2026-12-31", 1200)]
    [InlineData("2026-03-01", "2026-03-31", 100)]
    [InlineData("2026-06-16", "2026-06-30", 50)]
    public void The_budget_is_of_the_chosen_period(string from, string until, int budget)
    {
        var costs = LineCosts.Of(new PaymentList([]), Power, Day(from), Day(until), Today)!;

        Assert.Equal(budget, Math.Round(costs.Budget, 2));
    }

    [Fact]
    public void A_new_amount_and_a_stop_count_from_their_date_in_the_budget()
    {
        var line = Line(LineKind.Bill,
            new AmountVersion(30, Rhythm.Monthly, new(2026, 1, 1)), new AmountVersion(60, Rhythm.Monthly, new(2026, 4, 16)))
            with { StoppedFrom = new DateOnly(2026, 5, 1) };

        var costs = LineCosts.Of(new PaymentList([]), line, new(2026, 4, 1), new(2026, 12, 31), Today)!;

        Assert.Equal(45m, Math.Round(costs.Budget, 2));
    }

    [Fact]
    public void Without_a_period_it_runs_from_the_first_month_with_a_payment_to_the_end_of_this_month()
    {
        var costs = Of(Power, Paid("2026-10-20", -100), Paid("2026-11-20", 40))!;

        Assert.Equal((new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)), (costs.From, costs.Until));
        Assert.Equal(300m, Math.Round(costs.Budget, 2));
    }

    [Fact]
    public void A_refund_line_has_no_costs()
    {
        Assert.Null(Of(Line(LineKind.Refund, Power.Versions[0]), Paid("2026-03-01", 100)));
    }

    private static LineCosts? Of(BudgetLine line, params Payment[] payments) =>
        LineCosts.Of(PaymentList.Of(payments, new PaymentFilter(1)), line, null, null, Today);

    private static BudgetLine Line(LineKind kind, params AmountVersion[] versions) =>
        new(1, "joint", "Home", "Power and gas", null, kind, versions, null);

    private static Payment Paid(string date, decimal amount) => new(
        Day(date).DayNumber, 1, Transaction(Day(date), amount), [new PlacedPart(amount, 1, null, null, "user", null)]);

    private static BankTransaction Transaction(DateOnly date, decimal amount) => new(
        "NL00TEST0123456789", $"{date:yyyyMMdd}", date, amount, "NL00TEST0000000001", "Sample", "", "Sample", null, null);

    private static DateOnly Day(string date) => DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
}
