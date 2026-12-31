namespace Pennywise.Core.Tests;

public sealed class RepaymentsTests
{
    private const string Joint = "NL00TEST0123456789";
    private const string Savings = "1000001";

    private static readonly DateOnly Day = new(2026, 12, 1);
    private static readonly Account[] Own =
    [
        new(1, Joint, "Joint", AccountKind.Joint, "joint"),
        new(2, Savings, "Savings", AccountKind.Pot, "joint"),
    ];
    private static readonly StoredTransaction Paid = Payment(1, -100m, "Ticket Shop", 0);
    private static readonly Advance ForKim = new(7, 1, "Kim", 100m, 0m, Day);

    [Fact]
    public void A_part_of_an_open_advance_is_proposed_and_leaves_the_rest_open()
    {
        var back = Payment(2, 60m, "Kim Voorbeeld", 40);

        var found = Assert.Single(Settlements.Repayments([ForKim], [Paid], [back], Own));

        Assert.Equal((Paid, back, PaidWith.PaidBack, 0m, "Kim"),
            (found.Payment, Assert.Single(found.Others), found.With, found.Difference, found.Person));
    }

    [Fact]
    public void What_closes_an_advance_shows_the_small_difference()
    {
        var found = Settlements.Repayments(
            [ForKim with { Back = 60m }], [Paid], [Payment(2, 39.50m, "Kim Voorbeeld", 3)], Own);

        Assert.Equal(0.50m, Assert.Single(found).Difference);
    }

    [Fact]
    public void Two_parts_are_proposed_and_no_more_than_is_open()
    {
        var found = Settlements.Repayments([ForKim], [Paid],
            [Payment(2, 60m, "Kim", 1), Payment(3, 40m, "Kim", 2), Payment(4, 40m, "Kim", 3)], Own);

        Assert.Equal([2L, 3L], found.Select(together => together.Others[0].Id));
    }

    [Theory]
    [InlineData(60, "Alex Voorbeeld", 1, "NL00TEST0000000002")]
    [InlineData(102, "Kim Voorbeeld", 1, "NL00TEST0000000002")]
    [InlineData(-60, "Kim Voorbeeld", 1, "NL00TEST0000000002")]
    [InlineData(60, "Kim Voorbeeld", -1, "NL00TEST0000000002")]
    [InlineData(60, "Kim Voorbeeld", 1, Savings)]
    public void Another_person_too_much_money_out_earlier_or_own_money_is_not_proposed(
        decimal amount, string sender, int days, string counter)
    {
        var payment = Payment(2, amount, sender, days, counter);

        Assert.Empty(Settlements.Repayments([ForKim], [Paid], [payment], Own));
    }

    [Fact]
    public void Of_two_advances_the_one_with_the_same_amount_is_taken()
    {
        var other = Payment(3, -25m, "Ticket Shop", 1);
        var second = new Advance(8, 3, "Kim", 25m, 0m, Day);

        var found = Settlements.Repayments([ForKim, second], [Paid, other], [Payment(2, 25m, "Kim", 2)], Own);

        Assert.Equal(other, Assert.Single(found).Payment);
    }

    [Fact]
    public void A_refused_repayment_claims_neither_the_payment_nor_the_advance()
    {
        var other = Payment(3, -60m, "Cinema", 40);
        var back = Payment(2, 60m, "Kim Voorbeeld", 40);
        var later = Payment(4, 100m, "Kim Voorbeeld", 41);
        var refused = new HashSet<string>
        {
            Settlements.Key(Assert.Single(Settlements.Repayments([ForKim], [Paid], [back], Own))),
        };
        Payment[] payments =
        [
            new(Paid.Id, 1, Paid.Transaction, [new PlacedPart(-100m, null, null, "Paid for Kim", "aad:t:sam", null, 7)]),
            new(back.Id, 1, back.Transaction, []), new(other.Id, 1, other.Transaction, []),
        ];

        var found = Assert.Single(
            Settlements.Propose(payments, new HashSet<long>(), [ForKim], Own, null, refused).ToSettle);
        var next = Settlements.Repayments([ForKim], [Paid], [back, later], Own, refused);

        Assert.Equal((other.Id, back.Id), (found.Payment.Id, Assert.Single(found.Others).Id));
        Assert.Equal(later.Id, Assert.Single(Assert.Single(next).Others).Id);
    }

    [Fact]
    public void A_settled_payment_is_no_example_for_the_model()
    {
        var settled = new Payment(1, 1, Paid.Transaction,
            [new PlacedPart(-100m, null, null, "Paid from Savings", "aad:t:sam", null, 5)]);

        Assert.Empty(Questions.Examples([settled], Naming.None));
    }

    private static StoredTransaction Payment(
        long id, decimal amount, string name, int days, string counter = "NL00TEST0000000002") =>
        new(id, 1, new BankTransaction(
            Joint, $"T{id}", Day.AddDays(days), amount, counter, name, "Overboeking", "Kaartjes", null, null));
}
