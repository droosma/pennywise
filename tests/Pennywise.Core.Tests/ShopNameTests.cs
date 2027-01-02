namespace Pennywise.Core.Tests;

public sealed class ShopNameTests
{
    private static readonly DateOnly Day = new(2026, 12, 1);

    [Fact]
    public void Branches_payment_services_capitals_a_cut_off_name_and_a_place_are_one_shop()
    {
        var question = Assert.Single(Questions.Group(Payments(
            "GREENMARKET 330 01", "GREENMARKET 330 13", "PAY*GREENMARKET Smit", "CCV*Greenmarket",
            "SumUp *Greenmarket", "Zettle_*GREENMARKET", "BCK*GREENMARKET 330 AMSTERD", "GREENMARKET UTRECHT NLD",
            "Greenmarket Station Amersf")));

        Assert.Equal(9, question.Payments.Count);
        Assert.Equal("greenmarket", question.Shop);
        Assert.Equal("Greenmarket", question.Title(Naming.None));
        Assert.Equal("greenmarket", question.Conditions!.Shop);
    }

    [Theory]
    [InlineData("De Molen", "De Linde")]
    [InlineData("Restaurant Oost", "Restaurant West")]
    [InlineData("Green", "Greenhouse")]
    [InlineData("Restaurant", "Restaurant Oost")]
    [InlineData("Restaurant 12", "Restaurant 14")]
    [InlineData("De", "De Linde")]
    public void In_doubt_they_are_different_shops(string one, string other) =>
        Assert.Equal(2, Questions.Group(Payments(one, other)).Count);

    [Fact]
    public void Money_that_comes_back_is_not_in_the_question_of_what_was_paid()
    {
        var questions = Questions.Group(
        [
            Payment(1, "Greenmarket 01", -10m), Payment(2, "Greenmarket 02", 10m),
        ]);

        Assert.Equal(2, questions.Count);
    }

    [Fact]
    public void A_payment_with_an_account_number_is_not_grouped_as_a_shop()
    {
        var one = Payment(1, "Greenmarket 01", -10m);
        var other = one with { Id = 2, Transaction = one.Transaction with { CounterAccount = "NL00TEST0000000002" } };

        Assert.Null(ShopName.Of(other.Transaction));
        Assert.Equal(2, Questions.Group([one, other]).Count);
    }

    [Fact]
    public void A_shop_rule_fits_each_branch_and_an_earlier_rule_for_one_branch_goes_first()
    {
        var shop = Rules.Suggest(Payment(1, "GREENMARKET 330 01", -10m).Transaction, new RuleTarget.Outside("shop"));
        var branch = new Rule(2, null, null, null, "Greenmarket Smit", false, new RuleTarget.Outside("branch"));

        Assert.Equal(new RuleTarget.Outside("shop"),
            Rules.Match(Payment(2, "PAY*GREENMARKET 7", -5m).Transaction, [], [shop, branch]));
        Assert.Equal(new RuleTarget.Outside("branch"),
            Rules.Match(Payment(3, "Greenmarket Smit", -5m).Transaction, [], [shop, branch]));
        Assert.Null(Rules.Match(Payment(4, "Greenmarketing", -5m).Transaction, [], [shop]));
    }

    [Fact]
    public void A_new_rule_for_the_shop_takes_the_place_of_the_rule_for_its_branch_only()
    {
        var shop = Rules.Suggest(Payment(1, "GREENMARKET 330 13", -10m).Transaction, new RuleTarget.Outside("shop"));
        var branch = new Rule(2, null, null, null, "GREENMARKET 330 01", false, new RuleTarget.Outside("branch"));

        Assert.True(Rules.SameConditions(branch, shop));
        Assert.False(Rules.SameConditions(branch with { TextContains = "Greenmarket Smit" }, shop));
    }

    private static List<OpenPayment> Payments(params string[] names) =>
        names.Select((name, index) => Payment(index + 1, name, -10m - index * 20m)).ToList();

    private static OpenPayment Payment(long id, string name, decimal amount) => new(id, 1, new BankTransaction(
        "NL00TEST0123456789", $"T{id}", Day.AddDays((int)id), amount, "", name, "Pinbetaling", "", null, null));
}
