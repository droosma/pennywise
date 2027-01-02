namespace Pennywise.Core.Tests;

public sealed class SuggestionsTests
{
    private const long Food = 1;
    private const long Fuel = 2;
    private static readonly DateOnly Day = new(2026, 12, 1);

    private readonly List<Payment> _placed = [];
    private long _ids = 100;

    private readonly List<BudgetLine> _lines = [Line(Food, "Food"), Line(Fuel, "Fuel")];

    [Fact]
    public void A_new_branch_of_a_known_shop_has_its_line_first_with_the_reason()
    {
        Placed(Food, "GREENMARKET 330 01", 49);
        var question = Open("PAY*GREENMARKET Smit");

        var fit = Fits.For(question, _lines, [], new Proposal(ProposalKind.Lines, [Fuel], 99, ""), Naming.None,
            known: Suggestions.Of(_placed))[0];

        Assert.Equal((Food, "49 of 49 times"), (Assert.Single(fit.LineIds), fit.Why));
    }

    [Theory]
    [InlineData(1, 0, null)]
    [InlineData(2, 0, "2 of 2 times")]
    [InlineData(8, 2, "8 of 10 times")]
    [InlineData(5, 5, null)]
    public void The_same_shop_needs_two_times_and_four_of_five_on_one_line(int food, int fuel, string? why)
    {
        Placed(Food, "Greenmarket 01", food);
        Placed(Fuel, "Greenmarket 02", fuel);

        Assert.Equal(why, Suggest(Open("Greenmarket 03"))?.Why);
    }

    [Fact]
    public void A_shop_that_was_placed_once_still_has_its_line_first_in_the_fits()
    {
        Placed(Food, "Greenmarket 01", 1);

        var fit = Assert.Single(Fits.For(
            Open("Greenmarket 02"), _lines, [], null, Naming.None, known: Suggestions.Of(_placed)));

        Assert.Equal(Fits.LastTime, fit.Why);
    }

    [Fact]
    public void A_party_on_different_lines_gets_no_suggestion_but_its_lines_are_first()
    {
        Placed(Food, "Greenmarket 01", 5);
        Placed(Fuel, "Greenmarket 02", 4);
        Placed(Food, "Somebody else", 40);
        var question = Open("Greenmarket 03");

        var fits = Fits.For(question, _lines, [], null, Naming.None, known: Suggestions.Of(_placed));

        Assert.Null(Suggest(question));
        Assert.Equal(["5 of 9 times", "4 of 9 times"], fits.Select(fit => fit.Why));
    }

    [Fact]
    public void A_payment_that_is_partly_outside_the_budget_is_on_no_clear_line()
    {
        Placed(Food, "Greenmarket 01", 2);
        for (var at = 0; at < _placed.Count; at++)
            _placed[at] = _placed[at] with
            {
                Parts = [.. _placed[at].Parts, _placed[at].Parts[0] with { LineId = null, Reason = "gift" }],
            };

        Assert.Null(Suggest(Open("Greenmarket 02")));
    }

    [Fact]
    public void A_line_that_has_stopped_is_not_suggested()
    {
        Placed(Food, "Greenmarket 01", 5);
        _lines[0] = _lines[0] with { StoppedFrom = Day.AddDays(-1) };

        Assert.Null(Suggest(Open("Greenmarket 02")));
    }

    [Theory]
    [InlineData(10, 0, Suggestions.Account)]
    [InlineData(12, 3, Suggestions.Account)]
    [InlineData(9, 0, null)]
    [InlineData(10, 3, null)]
    public void An_account_with_a_clear_line_gives_it_to_a_new_party(int food, int fuel, string? why)
    {
        Placed(Food, "Voorbeeld Baker", food, account: 3);
        Placed(Fuel, "Voorbeeld Pump", fuel, account: 3);

        Assert.Equal(why, Suggest(Open("Voorbeeld Cheese", account: 3))?.Why);
        Assert.Null(Suggest(Open("Voorbeeld Cheese", account: 4)));
    }

    [Fact]
    public void The_payments_that_the_purpose_of_an_account_placed_count_for_the_account()
    {
        Placed(Food, "Voorbeeld Baker", 10, account: 3, byPurpose: true);

        Assert.Equal(Suggestions.Account, Suggest(Open("Voorbeeld Cheese", account: 3))?.Why);
    }

    [Fact]
    public void The_line_of_the_account_is_not_suggested_for_a_shop_that_was_on_another_line()
    {
        Placed(Food, "Voorbeeld Baker", 20, account: 3);
        Placed(Fuel, "Greenmarket 01", 1, account: 3);

        Assert.Null(Suggest(Open("Greenmarket 02", account: 3)));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(10, Suggestions.Account)]
    public void A_question_of_two_accounts_needs_the_same_clear_line_on_each(int ofOther, string? why)
    {
        Placed(Food, "Voorbeeld Baker", 10, account: 3);
        Placed(Food, "Voorbeeld Butcher", ofOther, account: 4);
        var question = Assert.Single(Questions.Group(
            [new OpenPayment(1, 3, Transaction(1, "Voorbeeld Cheese")), new OpenPayment(2, 4, Transaction(2, "Voorbeeld Cheese"))]));

        Assert.Equal(why, Suggest(question)?.Why);
    }

    [Fact]
    public void Money_received_does_not_get_the_line_of_the_account()
    {
        Placed(Food, "Voorbeeld Baker", 10, account: 3);
        var received = Transaction(1, "Voorbeeld Cheese") with { Amount = 10m };

        Assert.Null(Suggest(Assert.Single(Questions.Group([new OpenPayment(1, 3, received)]))));
    }

    private Suggestion? Suggest(Question question) => Suggestions.Of(_placed).For(question, _lines);

    private static BudgetLine Line(long id, string name) => new(
        id, BudgetView.Joint, "Household", name, null, LineKind.Bill,
        [new AmountVersion(100m, Rhythm.Monthly, null)], null);

    private void Placed(long line, string name, int times, long account = 1, bool byPurpose = false)
    {
        for (var time = 0; time < times; time++)
        {
            var id = _ids++;
            _placed.Add(new Payment(id, account, Transaction(id, name),
                [new PlacedPart(-10m, line, null, null, byPurpose ? null : "aad:test:sam", null) { ByPurpose = byPurpose }]));
        }
    }

    private static Question Open(string name, long account = 1) =>
        Assert.Single(Questions.Group([new OpenPayment(1, account, Transaction(1, name))]));

    private static BankTransaction Transaction(long id, string name) => new(
        "NL00TEST0123456789", $"T{id}", Day, -10m, "", name, "Pinbetaling", "", null, null);
}
