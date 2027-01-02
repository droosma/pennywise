using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class RulesTests
{
    private const string Bills = "NL00TEST0123456789";
    private const string Company = "NL00TEST0000000002";

    private static readonly IReadOnlyList<Account> Own =
    [
        new(1, Bills, "Rekening vaste lasten", AccountKind.Bills, "joint"),
        new(2, "1000001", "Spaarrekening", AccountKind.Pot, "joint"),
    ];

    [Fact]
    public void A_payment_to_an_own_account_is_a_transfer_also_when_a_rule_matches() =>
        Assert.Equal(
            new RuleTarget.Transfer(2),
            Rules.Match(Payment(-250m, counter: "1000001"), Own, [Rule(1, Lines(10), counter: "1000001", moneyIn: false)]));

    [Fact]
    public void The_same_counter_account_with_two_creditor_ids_goes_to_two_lines()
    {
        Rule[] rules =
        [
            Rule(1, Lines(10), counter: Company, creditor: "TEST-CREDITOR-1"),
            Rule(2, Lines(20), counter: Company, creditor: "TEST-CREDITOR-2"),
        ];

        Assert.Equal(Lines(10), Rules.Match(Payment(-10m, creditor: "TEST-CREDITOR-1"), Own, rules));
        Assert.Equal(Lines(20), Rules.Match(Payment(-10m, creditor: "TEST-CREDITOR-2"), Own, rules));
        Assert.Null(Rules.Match(Payment(-10m, creditor: "TEST-CREDITOR-3"), Own, rules));
    }

    [Fact]
    public void The_rule_with_the_most_fields_wins() =>
        Assert.Equal(
            Lines(20),
            Rules.Match(Payment(-10m, mandate: "MND-TEST-001"), Own,
            [
                Rule(1, Lines(10), counter: Company),
                Rule(2, Lines(20), counter: Company, mandate: "MND-TEST-001"),
                Rule(3, Lines(30), counter: Company),
            ]));

    [Fact]
    public void A_rule_with_a_direction_wins_over_the_same_rule_without_one()
    {
        Rule[] rules =
        [
            Rule(1, Lines(10), counter: Company),
            Rule(2, Lines(20), counter: Company, moneyIn: true),
        ];

        Assert.Equal(Lines(20), Rules.Match(Payment(10m), Own, rules));
        Assert.Equal(Lines(10), Rules.Match(Payment(-10m), Own, rules));
    }

    [Fact]
    public void Two_rules_that_fit_equally_well_and_disagree_give_no_match() =>
        Assert.Null(Rules.Match(Payment(-10m, creditor: "TEST-CREDITOR-1"), Own,
        [
            Rule(1, Lines(10), counter: Company),
            Rule(2, Lines(20), creditor: "TEST-CREDITOR-1"),
        ]));

    [Fact]
    public void Two_rules_that_agree_give_their_target_in_any_order_of_the_lines() =>
        Assert.Equal(
            Lines(10, 20),
            Rules.Match(Payment(-10m, creditor: "TEST-CREDITOR-1"), Own,
            [
                Rule(1, Lines(10, 20), counter: Company),
                Rule(2, Lines(20, 10), creditor: "TEST-CREDITOR-1"),
            ]));

    [Theory]
    [InlineData(true, -10, false)]
    [InlineData(true, 10, true)]
    [InlineData(false, 10, false)]
    [InlineData(false, -10, true)]
    public void A_rule_places_money_in_one_direction_only(bool moneyIn, int amount, bool placed) =>
        Assert.Equal(placed, Rules.Match(Payment(amount), Own, [Rule(1, Lines(10), counter: Company, moneyIn: moneyIn)]) is not null);

    [Theory]
    [InlineData("premie woonverzekering", true)]
    [InlineData("PREMIE 20260099 Woonverzekering", true)]
    [InlineData("Premie 000123 woonverzekering", true)]
    [InlineData("Premie reisverzekering", false)]
    public void A_text_rule_ignores_case_and_long_numbers(string text, bool placed) =>
        Assert.Equal(placed, Rules.Match(
            Payment(-10m, description: "Premie 55501234\nwoonverzekering polis 7"), Own,
            [Rule(1, Lines(10), text: text)]) is not null);

    [Theory]
    [InlineData(null)]
    [InlineData("123456")]
    public void A_rule_with_nothing_to_recognise_places_nothing(string? text) =>
        Assert.Null(Rules.Match(Payment(-10m), Own, [Rule(1, Lines(10), text: text, moneyIn: false)]));

    [Fact]
    public void A_rule_never_makes_a_transfer_to_the_account_itself() =>
        Assert.Null(Rules.Match(Payment(-10m), Own, [Rule(1, new RuleTarget.Transfer(1), counter: Company)]));

    [Fact]
    public void A_counter_account_that_is_the_account_itself_is_not_a_transfer() =>
        Assert.Null(Rules.Match(Payment(-10m, counter: Bills), Own, []));

    [Fact]
    public void A_suggested_rule_for_a_direct_debit_uses_the_stable_fields()
    {
        var december = Payment(-48.75m, creditor: "TEST-CREDITOR-1", mandate: "MND-TEST-001", description: "Termijn december");
        var january = december with { Amount = -51m, Description = "Termijn januari" };

        var rule = Rules.Suggest(december, Lines(10));

        Assert.Equal(new Rule(0, Company, "TEST-CREDITOR-1", "MND-TEST-001", null, false, Lines(10)), rule);
        Assert.Equal(Lines(10), Rules.Match(january, Own, [rule]));
        Assert.Null(Rules.Match(january with { Mandate = "MND-TEST-002" }, Own, [rule]));
    }

    [Fact]
    public void A_suggested_rule_without_numbers_names_the_shop_without_the_number_of_the_branch()
    {
        var first = Payment(-12m, counter: "") with { CounterName = "Voorbeeld Winkel 004512" };

        var rule = Rules.Suggest(first, new RuleTarget.Outside("Cadeau"));

        Assert.Equal(("voorbeeld winkel", null), (rule.Shop, rule.TextContains));
        Assert.Equal(
            new RuleTarget.Outside("Cadeau"),
            Rules.Match(first with { CounterName = "VOORBEELD WINKEL 009981" }, Own, [rule]));
    }

    [Fact]
    public void A_suggested_rule_for_money_in_without_a_number_or_name_uses_the_description()
    {
        var first = Payment(25m, counter: "", description: "Terugbetaling statiegeld 004512") with { CounterName = "" };

        var rule = Rules.Suggest(first, Lines(10));

        Assert.Equal("Terugbetaling statiegeld", rule.TextContains);
        Assert.True(rule.MoneyIn);
        Assert.Equal(
            Lines(10),
            Rules.Match(first with { Amount = 30m, Description = "TERUGBETALING STATIEGELD 009981" }, Own, [rule]));
    }

    [Fact]
    public void An_own_account_number_written_in_groups_is_still_a_transfer()
    {
        Account[] own = [.. Own, new(3, "NL00 TEST 0000 0000 03", "Buffer", AccountKind.Pot, "joint")];

        Assert.Equal(new RuleTarget.Transfer(3), Rules.Match(Payment(-250m, counter: "NL00TEST0000000003"), own, []));
    }

    [Fact]
    public void A_rule_with_an_account_number_written_in_groups_still_matches() =>
        Assert.Equal(
            Lines(10),
            Rules.Match(Payment(-10m), Own, [Rule(1, Lines(10), counter: "NL00 TEST 0000 0000 02")]));

    [Fact]
    public void A_rule_divides_a_payment_older_than_a_line_in_the_same_way_as_a_question_does()
    {
        BudgetLine[] lines = [Line(10, 300m, null), Line(20, 100m, new DateOnly(2027, 1, 1))];
        var transaction = Payment(-100m);
        var question = Questions.Group([new OpenPayment(1, 1, transaction)])[0];
        var proposal = new Proposal(ProposalKind.Lines, [10, 20], 100, "");

        var byRule = Rules.Place(transaction, Own, [Rule(1, Lines(10, 20), counter: Company)], lines);
        var byQuestion = Approval.Of(question, proposal, lines, "none").Placements[0].Placement;

        Assert.Equal([(10L, -75m), (20L, -25m)], Assert.IsType<Placement.OnLines>(byRule?.Placement).Parts);
        Assert.Equal([(10L, -75m), (20L, -25m)], Assert.IsType<Placement.OnLines>(byQuestion).Parts);
    }

    [Fact]
    public void A_next_bill_that_is_older_than_a_line_keeps_the_parts_that_were_said()
    {
        BudgetLine[] lines = [Line(10, 300m, null), Line(20, 100m, new DateOnly(2027, 1, 1))];
        var transaction = Payment(-100m);
        var party = Core.Bills.PartyKey(transaction)!;
        var parts = new BillParts(1, party, [new(10, 40m), new(20, 60m)], new DateOnly(2026, 1, 1));

        var placed = Rules.Place(transaction, Own, [Rule(1, new RuleTarget.Bill(party), counter: Company)], lines, [parts]);

        Assert.Equal([(10L, -40m), (20L, -60m)], Assert.IsType<Placement.OnLines>(placed?.Placement).Parts);
    }

    private static BudgetLine Line(long id, decimal amount, DateOnly? from) =>
        new(id, "joint", "Huis", $"Regel {id}", null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Yearly, from)], null);

    private static RuleTarget.Lines Lines(params long[] ids) => new(ids);

    private static Rule Rule(long id, RuleTarget target, string? counter = null, string? creditor = null,
        string? mandate = null, string? text = null, bool? moneyIn = null) =>
        new(id, counter, creditor, mandate, text, moneyIn, target);

    private static BankTransaction Payment(decimal amount, string counter = Company, string? creditor = null,
        string? mandate = null, string description = "Betaling") =>
        new(Bills, "T1", new DateOnly(2026, 12, 1), amount, counter, "Voorbeeld BV", "Incasso", description, mandate, creditor);

    [Theory]
    [InlineData(1200, AccountKind.Joint, true)]
    [InlineData(1350, AccountKind.Joint, true)]
    [InlineData(80, AccountKind.Joint, false)]
    [InlineData(-1200, AccountKind.Joint, false)]
    [InlineData(1200, AccountKind.Pot, false)]
    public void A_rule_for_a_deposit_places_only_money_in_on_the_joint_account_within_its_amounts(
        decimal amount, AccountKind kind, bool deposit)
    {
        var own = new Account(1, "NL00TEST0123456789", "Joint", kind, "joint");
        var rule = new Rule(7, "NL00TEST0000000001", null, null, null, null, new RuleTarget.Deposit("Kim"),
            new AmountRange(1080m, 1485m));
        var transaction = new BankTransaction(own.Number, "T1", new DateOnly(2026, 12, 20), amount,
            "NL00TEST0000000001", "K. Example", "", "", null, null);

        var placed = Rules.Place(transaction, [own], [rule], []);

        Assert.Equal(deposit ? new Placement.Deposit("Kim", new DateOnly(2027, 1, 1)) : null, placed?.Placement);
    }

    [Fact]
    public void A_rule_with_amounts_wins_over_a_rule_for_the_same_party_without_them()
    {
        var own = new Account(1, "NL00TEST0123456789", "Joint", AccountKind.Joint, "joint");
        var deposit = new Rule(1, "NL00TEST0000000001", null, null, null, true, new RuleTarget.Deposit("Kim"),
            new AmountRange(1080m, 1320m));
        var other = new Rule(2, "NL00TEST0000000001", null, null, null, true, new RuleTarget.Outside("repayment"));
        var transaction = new BankTransaction(own.Number, "T1", new DateOnly(2026, 12, 20), 1200m,
            "NL00TEST0000000001", "K. Example", "", "", null, null);

        Assert.Equal(deposit.Target, Rules.Match(transaction, [own], [other, deposit]));
        Assert.Equal(other.Target, Rules.Match(transaction with { Amount = 80m }, [own], [other, deposit]));
        Assert.False(Rules.SameConditions(deposit, other));
    }
}
