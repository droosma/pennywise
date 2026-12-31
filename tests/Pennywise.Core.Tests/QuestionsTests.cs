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

    [Fact]
    public void The_model_gets_the_words_without_the_codes_of_the_bank()
    {
        const string creditor = "NL00ZZZ000000000000";
        var transaction = new BankTransaction("NL00TEST0123456789", "REF-900001", new DateOnly(2026, 12, 1), -20m,
            "NL00TEST0000000002", "Voorbeeld Water", "Incasso", "Premie MND-TEST-001 REF-900001", "MND-TEST-001",
            creditor);
        var asked = Assert.Single(Questions.Group([new OpenPayment(1, 1, transaction)])).ForModel(Naming.None);
        var example = Assert.Single(Questions.Examples(
            [new Payment(1, 1, transaction, [new PlacedPart(-20m, null, null, "gift", "aad:test:sam", null)])], Naming.None));

        foreach (var group in new[] { asked, example.Group })
        {
            Assert.Equal("Voorbeeld Water", group.Holder);
            Assert.Equal(["Premie"], group.Descriptions);
        }
    }

    [Fact]
    public void The_model_never_gets_the_account_number_of_the_other_party()
    {
        var transaction = new BankTransaction("NL00TEST0123456789", "T1", new DateOnly(2026, 12, 1), -20m,
            "NL00TEST0000000002", "", "Overschrijving", "1000001", null, null);

        var asked = Assert.Single(Questions.Group([new OpenPayment(1, 1, transaction)])).ForModel(Naming.None);

        Assert.Equal("Unknown party", asked.Holder);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 2)]
    public void An_example_without_a_usable_part_is_refused(int one, int other) =>
        Assert.Throws<ArgumentException>(() => Split.InProportion(10m, [(1, one), (2, other)]));

    [Fact]
    public void A_clearly_different_amount_of_the_same_party_is_a_question_of_its_own()
    {
        var questions = Questions.Group(
        [
            .. Enumerable.Range(1, 12).Select(id => Payment(id, id, 1200m, "NL00TEST0000000001")),
            Payment(13, 13, 80m, "NL00TEST0000000001"),
        ]);

        Assert.Equal([12, 1], questions.Select(question => question.Payments.Count));
        Assert.Equal(2, questions.Select(Questions.Key).Distinct().Count());
    }

    [Theory]
    [InlineData(1200, 1350, 1)]
    [InlineData(100, 125, 1)]
    [InlineData(125, 93.75, 1)]
    [InlineData(100, 134, 2)]
    public void Amounts_are_alike_up_to_a_quarter_from_the_middle_one(decimal one, decimal other, int count) =>
        Assert.Equal(count, Questions.Group(
            [Payment(1, 1, one, "NL00TEST0000000001"), Payment(2, 2, other, "NL00TEST0000000001")]).Count);

    [Fact]
    public void Each_question_stays_one_question_when_it_is_grouped_again()
    {
        var questions = Questions.Group(new[] { 10m, 10m, 10m, 90m, 100m, 120m, 124m, 160m }
            .Select((amount, index) => Payment(index + 1, index + 1, -amount, "NL00TEST0000000001")));

        Assert.Equal(8, questions.Sum(question => question.Payments.Count));
        Assert.All(questions, question => Assert.Single(Questions.Group(question.Payments)));
    }

    [Fact]
    public void Direct_debits_of_one_party_are_one_question_at_any_amount()
    {
        var questions = Questions.Group(new[] { -20m, -500m }.Select((amount, index) =>
        {
            var payment = Payment(index + 1, index + 1, amount, "NL00TEST0000000001");
            return payment with { Transaction = payment.Transaction with { CreditorId = "NL00ZZZ000000000001" } };
        }));

        Assert.Equal(2, Assert.Single(questions).Payments.Count);
    }

    private static OpenPayment Payment(long id, int day, decimal amount, string counter) => new(id, 1,
        new BankTransaction("NL00TEST0123456789", $"T{id}", new DateOnly(2026, 12, day), amount, counter, "", "", "", null, null));
}
