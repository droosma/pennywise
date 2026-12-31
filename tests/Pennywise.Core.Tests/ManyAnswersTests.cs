namespace Pennywise.Core.Tests;

public sealed class ManyAnswersTests
{
    private static readonly DateOnly Date = new(2026, 12, 1);

    [Fact]
    public void A_line_with_parts_is_one_choice_and_a_payment_on_it_is_divided_to_the_cent()
    {
        var lines = new[] { Line(1, "Contents", 20m), Line(2, "Liability", 10m) };

        var choice = Assert.Single(ManyAnswers.Lines(lines, Date));
        var answer = ManyAnswers.OnLines(Asked(1, -10m), choice.LineIds, lines)!;

        Assert.Equal("Insurance, 2 parts", choice.Name);
        var placed = Assert.IsType<Placement.OnLines>(Assert.Single(answer.Placements).Placement);
        Assert.Equal(-10m, placed.Parts.Sum(part => part.Amount));
    }

    [Fact]
    public void Two_questions_with_the_same_conditions_make_one_rule()
    {
        var answers = new[] { ManyAnswers.Outside(Asked(1, -10m)), ManyAnswers.Outside(Asked(2, -90m)) };

        var made = ManyAnswers.WithRules(answers, always: true, every: true);

        Assert.Single(made, group => group.Rule is not null);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("bakker 12,50", true)]
    [InlineData("cafe", true)]
    [InlineData("slager", false)]
    public void A_search_needs_every_word(string search, bool found) =>
        Assert.Equal(found, ManyAnswers.Finds(search, ["Voorbeeld Bakker", "Café", "€ 12,50"]));

    private static BudgetLine Line(long id, string part, decimal amount) =>
        new(id, "joint", "Home", "Insurance", part, LineKind.Bill,
            [new AmountVersion(amount, Rhythm.Monthly, null)], null);

    private static Question Asked(long id, decimal amount) => Assert.Single(Questions.Group([new OpenPayment(id, 1,
        new BankTransaction("NL00TEST0123456789", $"R{id}", Date, amount, "NL00TEST0000000002", "Voorbeeld", "", "", null, null))]));
}
