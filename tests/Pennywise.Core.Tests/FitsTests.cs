namespace Pennywise.Core.Tests;

public sealed class FitsTests
{
    private const string Town = "NL00TEST0000000005";

    private static readonly DateOnly Paid = new(2026, 2, 24);

    [Fact]
    public void The_sum_of_all_parts_of_a_line_is_the_first_fit()
    {
        var taxes = Enumerable.Range(1, 7).Select(number => Line(number, "Local taxes", 100m + number, $"Tax {number}")).ToList();

        var fit = For(Payment(728m, "Assessment 2026"), taxes)[0];

        Assert.Equal("Local taxes, all 7 parts", fit.Name);
        Assert.Equal("same amount", fit.Why);
        Assert.Equal([1L, 2, 3, 4, 5, 6, 7], fit.LineIds);
    }

    [Theory]
    [InlineData(98, true)]
    [InlineData(102, true)]
    [InlineData(97.99, false)]
    [InlineData(102.01, false)]
    public void An_amount_fits_when_it_is_at_most_two_percent_off(double paid, bool fits)
    {
        var found = For(Payment((decimal)paid, "x"), [Line(1, "Water", 100m)]);

        Assert.Equal(fits ? ["same amount"] : [], found.Select(fit => fit.Why));
    }

    [Fact]
    public void The_line_chosen_last_time_for_the_same_party_comes_before_the_guess_the_amount_and_the_name()
    {
        List<BudgetLine> lines = [Line(1, "Water", 20m), Line(2, "Sewer", 90m), Line(3, "Waste", 50m), Line(4, "Parking", 80m)];
        var earlier = new PlacedExample(
            new Question([new OpenPayment(9, 1, Payment(30m, "before"))], null).ForModel(Naming.None), ProposalKind.Lines, [2]);

        var found = Fits.For(Question(Payment(20m, "Parking")), lines, [earlier],
            new Proposal(ProposalKind.Lines, [3], 60, "made up"), Naming.None);

        Assert.Equal(
            [("Sewer", "chosen last time"), ("Waste", "the guess of the model"), ("Water", "same amount"), ("Parking", "the name fits")],
            found.Select(fit => (fit.Name, fit.Why)));
    }

    [Fact]
    public void The_line_chosen_last_time_is_also_found_for_a_company_with_a_given_name()
    {
        var naming = new Naming(new Dictionary<string, string> { [$"account:{Town}"] = "Town hall" }, []);
        var earlier = new PlacedExample(Question(Payment(30m, "before")).ForModel(naming), ProposalKind.Lines, [1]);

        var found = Fits.For(Question(Payment(20m, "x")), [Line(1, "Water", 90m)], [earlier], null, naming);

        Assert.Equal(["chosen last time"], found.Select(fit => fit.Why));
    }

    [Fact]
    public void The_line_chosen_last_time_is_found_for_a_person_of_the_household_with_other_words()
    {
        var naming = new Naming(new Dictionary<string, string>(), ["Sample Town"]);
        var before = new Payment(9, 1, Payment(30m, "Zakgeld januari"), [new PlacedPart(30m, 1, null, null, "aad:test:sam", null)]);
        var earlier = Questions.Examples([before], naming);

        var found = Fits.For(Question(Payment(20m, "Zakgeld februari")), [Line(1, "Water", 90m)], earlier, null, naming);

        Assert.Equal(["chosen last time"], found.Select(fit => fit.Why));
    }

    [Fact]
    public void There_are_at_most_four_fits_and_each_choice_is_there_once()
    {
        var lines = Enumerable.Range(1, 6).Select(number => Line(number, $"Water {number}", 20m)).ToList();

        var found = For(Payment(20m, "water"), lines);

        Assert.Equal(4, found.Count);
        Assert.Equal(4, found.Select(fit => fit.Name).Distinct().Count());
    }

    [Theory]
    [InlineData("tax and dog", false)]
    [InlineData("Assurantie CAFÉ", true)]
    public void A_name_fits_on_a_whole_word_of_four_letters_or_more(string description, bool fits)
    {
        var found = For(Payment(5m, description), [Line(1, "Dog tax", 100m), Line(2, "Cafe", 100m)]);

        Assert.Equal(fits ? ["Cafe"] : [], found.Select(fit => fit.Name));
    }

    [Fact]
    public void A_line_that_stopped_before_the_payment_is_not_a_fit()
    {
        var stopped = Line(1, "Water", 20m) with { StoppedFrom = Paid };
        var earlier = new PlacedExample(Question(Payment(20m, "before")).ForModel(Naming.None), ProposalKind.Lines, [1]);

        Assert.Empty(Fits.For(Question(Payment(20m, "Water")), [stopped], [earlier],
            new Proposal(ProposalKind.Lines, [1], 60, "made up"), Naming.None));
    }

    [Fact]
    public void Money_that_comes_in_offers_the_cost_line_with_a_fitting_name_as_paying_a_part_of_it()
    {
        var back = Payment(-40m, "Charging the car at home");
        var refund = Line(2, "Charging refund", 100m) with { Kind = LineKind.Refund };

        var found = For(back, [Line(1, "Charging", 40m), refund]);

        Assert.Equal(
            [("Charging", "pays a part of this cost"), ("Charging refund", "the name fits")],
            found.Select(fit => (fit.Name, fit.Why)));
    }

    private static IReadOnlyList<Fit> For(BankTransaction payment, IReadOnlyList<BudgetLine> lines) =>
        Fits.For(Question(payment), lines, [], null, Naming.None);

    private static Question Question(BankTransaction payment) => new([new OpenPayment(1, 1, payment)], null);

    private static BankTransaction Payment(decimal amount, string description) => new(
        "NL00TEST0123456789", "T1", Paid, -amount, Town, "Sample Town", "", description, null, null);

    private static BudgetLine Line(long id, string name, decimal yearly, string? part = null) => new(
        id, "joint", "Home", name, part, LineKind.Bill, [new AmountVersion(yearly, Rhythm.Yearly, null)], null);
}
