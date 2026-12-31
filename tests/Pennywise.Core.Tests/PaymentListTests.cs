namespace Pennywise.Core.Tests;

public sealed class PaymentListTests
{
    [Fact]
    public void The_total_of_a_line_is_the_sum_of_its_parts_of_the_payments()
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2026, 1, 1), -30m, Part(-10m, 1), Part(-20m, 2)),
            Payment(2, new DateOnly(2026, 2, 1), -5m, Part(-5m, 1)),
            Payment(3, new DateOnly(2026, 3, 1), -7m, Part(-7m, 2)),
            Payment(4, new DateOnly(2026, 4, 1), -9m),
        ], new PaymentFilter(LineId: 1));

        Assert.Equal([2L, 1L], list.Rows.Select(row => row.Payment.Id));
        Assert.Equal([-5m, -10m], list.Rows.Select(row => row.Amount));
        Assert.Equal(-15m, list.Total);
    }

    [Fact]
    public void A_period_includes_both_its_ends_and_payments_that_are_not_placed_are_counted_apart()
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2025, 12, 31), -1m),
            Payment(2, new DateOnly(2026, 1, 1), -2m),
            Payment(3, new DateOnly(2026, 12, 31), -4m, Part(-4m, 1)),
            Payment(4, new DateOnly(2027, 1, 1), -8m),
        ], new PaymentFilter(From: new DateOnly(2026, 1, 1), Until: new DateOnly(2026, 12, 31)));

        Assert.Equal(-6m, list.Total);
        Assert.Equal([2L], list.Unplaced.Select(row => row.Payment.Id));
    }

    [Theory]
    [InlineData(PaymentKind.ToDo, "1")]
    [InlineData(PaymentKind.OwnAccounts, "2")]
    [InlineData(PaymentKind.NotInTheBudget, "3")]
    public void A_kind_shows_only_its_payments(PaymentKind kind, string found)
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2026, 1, 1), -1m),
            Payment(2, new DateOnly(2026, 1, 1), -2m, new PlacedPart(-2m, null, 7, null, null, null)),
            Payment(3, new DateOnly(2026, 1, 1), -3m, new PlacedPart(-3m, null, null, "gift", null, null)),
            Payment(4, new DateOnly(2026, 1, 1), -4m, Part(-4m, 1)),
        ], new PaymentFilter(Kind: kind));

        Assert.Equal(found, string.Join(',', list.Rows.Select(row => row.Payment.Id)));
    }

    [Fact]
    public void A_month_sums_what_went_out_and_came_in_and_moves_only_when_asked()
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2026, 1, 1), -30m),
            Payment(2, new DateOnly(2026, 1, 2), 100m),
            Payment(3, new DateOnly(2026, 1, 3), -400m, new PlacedPart(-400m, null, 7, null, null, null)),
        ], new PaymentFilter());

        Assert.Equal([new MonthTotal(new DateOnly(2026, 1, 1), -30m, 100m)], list.Months(false));
        Assert.Equal([new MonthTotal(new DateOnly(2026, 1, 1), -430m, 100m)], list.Months(true));
    }

    [Theory]
    [InlineData("1234,50", 1)]
    [InlineData("€ 1.234,50", 1)]
    [InlineData("− € 1.234,50", 1)]
    [InlineData("+ € 1.234,50", 1)]
    [InlineData("234,50", 0)]
    [InlineData("1234", 1)]
    [InlineData("€ 1.234", 1)]
    [InlineData("1234.50", 1)]
    [InlineData("123", 0)]
    [InlineData("€", 0)]
    public void A_search_finds_an_amount_as_it_starts(string search, int found)
    {
        var list = PaymentList.Of(
            [Payment(1, new DateOnly(2026, 1, 1), -1234.50m)], new PaymentFilter(Search: search));

        Assert.Equal(found, list.Rows.Count);
    }

    [Theory]
    [InlineData("%", 1)]
    [InlineData("_", 2)]
    [InlineData("WINKEL", 3)]
    [InlineData("test0000", 3)]
    public void A_search_takes_every_sign_as_it_is(string search, int found)
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2026, 1, 1), -1m, "10% korting"),
            Payment(2, new DateOnly(2026, 1, 1), -1m, "order_1"),
            Payment(3, new DateOnly(2026, 1, 1), -1m, "gewoon"),
        ], new PaymentFilter(Search: search));

        if (found == 3)
            Assert.Equal(3, list.Rows.Count);
        else
            Assert.Equal((long)found, Assert.Single(list.Rows).Payment.Id);
    }

    [Theory]
    [InlineData("REF-900001")]
    [InlineData("MND-TEST-001")]
    [InlineData("NL00ZZZ000000000000")]
    public void A_search_looks_in_the_reference_the_mandate_and_the_creditor_id(string search)
    {
        var coded = Payment(1, new DateOnly(2026, 1, 1), -1m, "Water");
        coded = coded with
        {
            Transaction = coded.Transaction with
            {
                Reference = "REF-900001", Mandate = "MND-TEST-001", CreditorId = "NL00ZZZ000000000000",
            },
        };

        var list = PaymentList.Of([coded, Payment(2, new DateOnly(2026, 1, 1), -1m, "Water")], new PaymentFilter(Search: search));

        Assert.Equal(1, Assert.Single(list.Rows).Payment.Id);
    }

    [Theory]
    [InlineData("Diverse verzekeringen")]
    [InlineData("due 1 December")]
    public void A_search_looks_in_the_readable_title_and_line(string search)
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2026, 1, 1), -1m, "Diverse 1000001 verzekeringen Vvd. 01-12-2026"),
            Payment(2, new DateOnly(2026, 1, 1), -1m, "gewoon"),
        ], new PaymentFilter(Search: search), new Naming(["Winkel"]));

        Assert.Equal(1, Assert.Single(list.Rows).Payment.Id);
    }

    [Fact]
    public void The_list_of_a_rule_has_only_the_payments_that_the_rule_placed()
    {
        var list = PaymentList.Of(
        [
            Payment(1, new DateOnly(2026, 1, 1), -30m, Part(-30m, 1) with { UserId = null, RuleId = 7 }),
            Payment(2, new DateOnly(2026, 2, 1), -5m, Part(-5m, 1)),
        ], new PaymentFilter(RuleId: 7));

        Assert.Equal([1L], list.Rows.Select(row => row.Payment.Id));
        Assert.Equal(-30m, list.Total);
    }

    private static PlacedPart Part(decimal amount, long line) => new(amount, line, null, null, "aad:test:sam", null);

    private static Payment Payment(long id, DateOnly date, decimal amount, params PlacedPart[] parts) =>
        Payment(id, date, amount, "", parts);

    private static Payment Payment(long id, DateOnly date, decimal amount, string description, params PlacedPart[] parts) =>
        new(id, 1, new BankTransaction("NL00TEST0123456789", $"R{id}", date, amount, "NL00TEST0000000001", "Winkel", "",
            description, null, null), parts);
}
