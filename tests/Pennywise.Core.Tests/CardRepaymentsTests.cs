using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class CardRepaymentsTests
{
    private const string JointNumber = "NL00TEST0000000011";
    private const string CardNumber = "000000000000";

    private static readonly Account Joint = new(1, JointNumber, "Joint", AccountKind.Joint, "joint");
    private static readonly Account Card = new(2, CardNumber, "Card", AccountKind.CreditCard, "joint");

    private static Payment OnCard(long id, decimal amount, int day = 10, params PlacedPart[] parts) =>
        new(id, Card.Id, new BankTransaction("", $"CARD:Repayment:x:{id}", new DateOnly(2026, 12, day), amount, "", "AFLOSSING",
            "", "", null, null), parts);

    private static Payment OnJoint(long id, decimal amount, int day = 10, string name = "Move", string counter = "",
        string? creditor = null, params PlacedPart[] parts) =>
        new(id, Joint.Id, new BankTransaction(JointNumber, $"K{id}", new DateOnly(2026, 12, day), amount, counter, name, "", "",
            null, creditor), parts);

    private static PlacedPart Transfer(long account) => new(0, null, account, null, null, null);

    private static IEnumerable<CardTransfer> Find(params Payment[] payments) => CardRepayments.Find(payments, [Joint, Card]);

    [Theory]
    [InlineData(6, true)]
    [InlineData(14, true)]
    [InlineData(5, false)]
    [InlineData(15, false)]
    public void A_credit_and_the_same_amount_out_within_four_days_are_one_transfer_on_both_sides(int day, bool pair)
    {
        var found = Find(OnCard(1, 64.95m), OnJoint(2, -64.95m, day));

        Assert.Equal(pair ? [new CardTransfer(1, Joint.Id), new CardTransfer(2, Card.Id)] : [], found);
    }

    [Fact]
    public void A_direct_debit_of_another_company_is_not_a_repayment() =>
        Assert.Empty(Find(OnCard(1, 64.95m), OnJoint(2, -64.95m, creditor: "NL00ZZZ000000000000")));

    [Fact]
    public void A_payment_that_names_the_card_is_taken_before_another_of_the_same_amount()
    {
        var found = Find(OnCard(1, 20m), OnJoint(2, -20m), OnJoint(3, -20m, 12, counter: CardNumber));

        Assert.Equal([new CardTransfer(1, Joint.Id), new CardTransfer(3, Card.Id)], found);
    }

    [Theory]
    [InlineData("Incasso ING creditcard", "", true)]
    [InlineData("Move 000000000000", "", true)]
    [InlineData("Move", CardNumber, true)]
    [InlineData("Move 0000000000001", "", false)]
    [InlineData("Yearly fee ING creditcard", "", false)]
    public void The_account_side_alone_is_a_transfer_when_it_names_the_card(string name, string counter, bool transfer) =>
        Assert.Equal(transfer ? [new CardTransfer(2, Card.Id)] : [], Find(OnJoint(2, -30m, name: name, counter: counter)));

    [Fact]
    public void An_account_side_that_is_already_a_transfer_pairs_with_the_card_side_only() =>
        Assert.Equal([new CardTransfer(1, Joint.Id)],
            Find(OnCard(1, 30m), OnJoint(2, -30m, name: "Incasso ING creditcard", parts: Transfer(2))));

    [Fact]
    public void A_repayment_that_was_answered_takes_the_account_side_when_it_comes() =>
        Assert.Equal([new CardTransfer(2, Card.Id)], Find(OnCard(1, 30m, parts: Transfer(1)), OnJoint(2, -30m)));

    [Fact]
    public void A_payment_that_a_rule_fits_is_not_taken_by_itself_but_is_after_the_answer_of_a_person()
    {
        var payment = OnJoint(2, -30m);
        var answer = Transfer(1) with { UserId = "sam" };

        Assert.Empty(CardRepayments.Find([OnCard(1, 30m), payment], [Joint, Card], _ => new Placement.Outside("Shop")));
        Assert.Equal([new CardTransfer(2, Card.Id)],
            CardRepayments.Find([OnCard(1, 30m, parts: answer), payment], [Joint, Card], _ => new Placement.Outside("Shop")));
    }

    [Fact]
    public void A_line_that_a_person_chose_after_the_pairing_stays()
    {
        var corrected = new PlacedPart(-30m, 7, null, null, "sam", null);

        Assert.Equal([new CardTransfer(1, null)], Find(OnCard(1, 30m, parts: Transfer(1)),
            OnJoint(2, -30m, name: "Incasso ING creditcard", parts: corrected)));
    }

    [Fact]
    public void A_named_payment_that_only_a_rule_placed_is_a_transfer_without_a_repayment()
    {
        var ruled = new PlacedPart(-30m, 7, null, null, null, 4);

        Assert.Equal([new CardTransfer(2, Card.Id)], Find(OnJoint(2, -30m, name: "Incasso ING creditcard", parts: ruled)));
        Assert.Empty(Find(OnJoint(2, -30m, name: "Incasso ING creditcard", parts: ruled with { UserId = "sam" })));
    }

    [Fact]
    public void A_named_payment_of_a_person_without_a_repayment_is_still_on_its_line()
    {
        var chosen = new PlacedPart(-30m, 7, null, null, "sam", null);
        var payment = OnJoint(2, -30m, name: "Incasso ING creditcard", parts: chosen);

        Assert.Equal([payment], CardRepayments.StillOnLines([payment], [Joint, Card]));
        Assert.Empty(CardRepayments.StillOnLines([payment, OnCard(1, 30m)], [Joint, Card]));
    }

    [Fact]
    public void After_the_answer_a_payment_that_a_person_placed_is_a_transfer_unless_it_was_settled()
    {
        var chosen = new PlacedPart(-30m, 7, null, null, "sam", null);
        var repayment = OnCard(1, 30m, parts: Transfer(1) with { UserId = "sam" });

        IReadOnlyList<CardTransfer> Answered(PlacedPart part) => CardRepayments.Find(
            [repayment, OnJoint(2, -30m, parts: part)], [Joint, Card], confirmed: new HashSet<long> { 1 });

        Assert.Equal([new CardTransfer(2, Card.Id)], Answered(chosen));
        Assert.Empty(Answered(chosen with { SettlementId = 3 }));
        Assert.Empty(Find(repayment, OnJoint(2, -30m, parts: chosen)));
    }

    [Fact]
    public void The_direct_debit_of_ING_pairs_with_two_cards_and_no_number()
    {
        var other = new Account(3, "111111111111", "Other card", AccountKind.CreditCard, "joint");

        var found = CardRepayments.Find(
            [OnCard(1, 30m), OnJoint(2, -30m, name: "Incasso ING creditcard", creditor: "NL00ZZZ000000000000")],
            [Joint, Card, other]);

        Assert.Equal([new CardTransfer(1, Joint.Id), new CardTransfer(2, Card.Id)], found);
    }

    [Fact]
    public void Two_repayments_of_one_amount_take_two_payments_and_not_one_twice()
    {
        var found = Find(OnCard(1, 10m, 1), OnCard(2, 10m, 2), OnJoint(3, -10m, 1), OnJoint(4, -10m, 2));

        Assert.Equal(
            [new CardTransfer(1, Joint.Id), new CardTransfer(3, Card.Id), new CardTransfer(2, Joint.Id), new CardTransfer(4, Card.Id)],
            found);
    }

    [Fact]
    public void An_answer_with_another_account_releases_the_earlier_partner()
    {
        var personal = new Account(3, "NL00TEST0000000022", "Personal", AccountKind.Personal, "sam");
        var other = new Payment(3, personal.Id, OnJoint(3, -30m).Transaction with { Account = personal.Number }, []);
        var repayment = OnCard(1, 30m, parts: Transfer(personal.Id) with { UserId = "sam" });

        var found = CardRepayments.Find([repayment, OnJoint(2, -30m, parts: Transfer(2)), other], [Joint, Card, personal]);

        Assert.Equal([new CardTransfer(3, Card.Id), new CardTransfer(2, null)], found);
    }

    [Fact]
    public void A_named_payment_of_a_later_file_takes_the_place_of_one_that_was_paired_by_amount()
    {
        var found = Find(OnCard(1, 30m, parts: Transfer(1)), OnJoint(2, -30m, parts: Transfer(2)),
            OnJoint(3, -30m, 12, counter: CardNumber));

        Assert.Equal([new CardTransfer(3, Card.Id), new CardTransfer(2, null)], found);
    }

    [Fact]
    public void A_transfer_to_the_card_that_a_person_or_a_rule_chose_is_never_released()
    {
        var repayment = OnCard(1, 30m, parts: new PlacedPart(30m, 7, null, null, "sam", null));

        Assert.Empty(Find(repayment, OnJoint(2, -30m, parts: Transfer(2) with { UserId = "sam" }),
            OnJoint(3, -30m, parts: Transfer(2) with { RuleId = 4 })));
        Assert.Equal([new CardTransfer(2, null)], Find(repayment, OnJoint(2, -30m, parts: Transfer(2))));
    }
}
