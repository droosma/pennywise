namespace Pennywise.Core.Tests;

public sealed class QuestionsTests
{
    [Fact]
    public void Payments_that_are_alike_are_one_question_and_the_largest_total_comes_first()
    {
        var questions = Questions.Group(
        [
            Payment(1, 1, -10m, "NL00TEST0000000001"),
            Payment(2, 2, -500m, "NL00TEST0000000002"),
            Payment(3, 3, -10m, "nl00 test 0000 0000 01"),
            Payment(4, 4, 10m, "NL00TEST0000000001"),
        ]);

        Assert.Equal([[2L], [3L, 1L], [4L]], questions.Select(question => question.Payments.Select(payment => payment.Id).ToArray()));
        Assert.Equal(-20m, questions[1].Total);
    }

    [Fact]
    public void Payments_with_nothing_to_make_a_rule_from_are_each_their_own_question()
    {
        var questions = Questions.Group([Payment(1, 1, -10m, ""), Payment(2, 2, -10m, "")]);

        Assert.Equal(2, questions.Count);
        Assert.All(questions, question => Assert.Null(question.Conditions));
    }

    [Fact]
    public void A_split_in_proportion_adds_up_to_the_cent()
    {
        var parts = Split.InProportion(-100m, [(1, 1m), (2, 1m), (3, 1m)]);

        Assert.Equal(-100m, parts.Sum(part => part.Amount));
        Assert.Equal([-33.33m, -33.33m, -33.34m], parts.Select(part => part.Amount));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 2)]
    public void An_example_without_a_usable_part_is_refused(int one, int other) =>
        Assert.Throws<ArgumentException>(() => Split.InProportion(10m, [(1, one), (2, other)]));

    private static OpenPayment Payment(long id, int day, decimal amount, string counter) => new(id, 1,
        new BankTransaction("NL00TEST0123456789", $"T{id}", new DateOnly(2026, 12, day), amount, counter, "", "", "", null, null));
}
