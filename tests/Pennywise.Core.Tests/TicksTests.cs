namespace Pennywise.Core.Tests;

public sealed class TicksTests
{
    private static OpenPayment Open(long id, string name) => new(id, 1, new BankTransaction(
        "NL00TEST0123456789", $"R{id}", new DateOnly(2026, 12, (int)id), -10m, $"NL00TEST00000000{name.Length:00}", name,
        "Betaalautomaat", "Aankoop", null, null));

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    public void Only_a_whole_group_can_get_a_rule_unless_the_user_asks_for_it(bool every, bool whole, bool rule)
    {
        OpenPayment[] payments = [Open(1, "Voorbeeld Bakker"), Open(2, "Voorbeeld Bakker")];
        var open = Questions.Group(payments);

        var ticked = Ticks.Groups(whole ? payments : [payments[0]], open, payments, every);

        var group = Assert.Single(ticked);
        Assert.Equal(whole ? 2 : 1, group.Payments.Count);
        Assert.Equal(rule, group.Conditions is not null);
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2, false, true)]
    public void A_divided_payment_keeps_what_it_has(int parts, bool unknown, bool keeps)
    {
        var payment = new Payment(1, 1, Open(1, "Voorbeeld Bakker").Transaction,
            Enumerable.Range(1, parts).Select(line => new PlacedPart(-5m, line, null, null, "user", null, Unknown: unknown)).ToList());

        Assert.Equal(keeps, Ticks.Keeps(payment));
    }

    [Theory]
    [InlineData(null, null, false, false)]
    [InlineData("Sam", null, false, true)]
    [InlineData(null, 1L, false, true)]
    [InlineData(null, null, true, true)]
    public void A_deposit_a_settled_payment_and_an_unknown_part_keep_what_they_have(
        string? person, long? settlement, bool unknown, bool keeps)
    {
        var payment = new Payment(1, 1, Open(1, "Voorbeeld Bakker").Transaction,
            [new PlacedPart(-10m, null, null, null, "user", null, settlement, person, Unknown: unknown)]);

        Assert.Equal(keeps, Ticks.Keeps(payment));
    }
}
