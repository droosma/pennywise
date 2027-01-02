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
    [InlineData("Taxi 1234", "Taxi Jansen")]
    [InlineData("Kapsalon 12", "Kapsalon Oost")]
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
    public void A_name_with_punctuation_is_shown_as_the_bank_writes_it()
    {
        var question = Assert.Single(Questions.Group(Payments("Voorbeeld's Pizza 12", "Voorbeeld's Pizza 14")));

        Assert.Equal("Voorbeeld's Pizza", question.Title(Naming.None));
    }

    [Theory]
    [InlineData("GREENMARKET 330 01", "GREENMARKET 330 01", null, "GREENMARKET 330 13")]
    [InlineData("PAY*GREENMARKET Smit", "PAY*GREENMARKET Smit", null, "Greenmarket")]
    [InlineData("PAY*GREENMARKET Smit", null, "greenmarket smit", "Greenmarket")]
    [InlineData("VOORBEELD SUPERMARKT 1234 UTRECHT", "VOORBEELD SUPERMARKT UTRECHT", null, "VOORBEELD SUPERMARKT 99")]
    public void A_rule_that_fits_only_the_answered_payment_is_replaced_by_the_rule_of_the_answer(
        string answered, string? text, string? shop, string conditions)
    {
        var old = new Rule(1, null, null, null, text, false, new RuleTarget.Outside("old"), Shop: shop);
        var payment = Payment(2, answered, -10m).Transaction;
        var made = Rules.Suggest(Payment(3, conditions, -10m).Transaction, new RuleTarget.Outside("new"));

        var learned = Rules.Learn(made, [old], [(2, payment)], new HashSet<long> { 2 }, [], []);

        Assert.Equal([old], learned.Replaced);
        Assert.Equal(new RuleTarget.Outside("new"), Rules.Match(payment, [], learned.Made));
    }

    [Fact]
    public void A_rule_that_also_places_another_payment_stays_and_the_answered_text_gets_its_own_rule()
    {
        var old = new Rule(1, null, null, null, null, false, new RuleTarget.Outside("old"), Shop: "greenmarket");
        var other = Payment(2, "GREENMARKET 330 13", -10m).Transaction;
        var payment = Payment(3, "GREENMARKET 330 1", -10m).Transaction;
        var made = Rules.Suggest(payment, new RuleTarget.Outside("new"));

        var learned = Rules.Learn(made, [old], [(2, other), (3, payment)], new HashSet<long> { 3 }, [], []);
        List<Rule> rules = [old, learned.Made.Single() with { Id = 2 }];

        Assert.Empty(learned.Replaced);
        Assert.Equal(new RuleTarget.Outside("new"), Rules.Match(payment with { Amount = -5m }, [], rules));
        Assert.Equal(new RuleTarget.Outside("old"), Rules.Match(other, [], rules));
    }

    [Fact]
    public void After_each_answer_the_same_text_goes_to_it_and_the_other_payments_stay_where_they_were()
    {
        string[] names =
        [
            "GREENMARKET 330 1", "GREENMARKET 330 13", "PAY*GREENMARKET Smit", "Greenmarket",
            "VOORBEELD SUPERMARKT 1234 UTRECHT", "VOORBEELD SUPERMARKT 99", "Voorbeeld Bakker Oost", "Taxi Jansen",
        ];
        var random = new Random(293);
        for (var run = 0; run < 500; run++)
        {
            var history = Enumerable.Range(1, 12)
                .Select(id => (Id: (long)id, Payment: Payment(id, names[random.Next(names.Length)], -10m).Transaction))
                .ToList();
            List<Rule> rules = [];
            long next = 1;
            for (var old = random.Next(4); old > 0; old--)
            {
                var from = history[random.Next(history.Count)].Payment;
                var made = Rules.Suggest(from, new RuleTarget.Outside($"{random.Next(3)}"));
                rules.Add(random.Next(2) == 0
                    ? made with { Id = next++ }
                    : made with { Id = next++, Shop = null, TextContains = from.CounterName });
            }

            for (var answer = 0; answer < 4; answer++)
            {
                var (id, payment) = history[random.Next(history.Count)];
                var target = new RuleTarget.Outside($"{random.Next(3)}");
                var before = history.Select(one => Rules.Match(one.Payment, [], rules)).ToList();

                var learned = Rules.Learn(
                    Rules.Suggest(payment, target), rules, history, new HashSet<long> { id }, [], []);
                rules = [.. rules.Except(learned.Replaced), .. learned.Made.Select(made => made with { Id = next++ })];

                var at = $"run {run}, answer {answer}, {payment.CounterName}";
                Assert.True(Rules.Match(payment with { Amount = -5m }, [], rules) == target, at);
                foreach (var (one, earlier) in history.Zip(before))
                    Assert.True(
                        earlier is null || one.Payment.CounterName == payment.CounterName
                            || Rules.Match(one.Payment, [], rules) == earlier,
                        $"{at} moved {one.Payment.CounterName}");
            }
        }
    }

    [Fact]
    public void The_plain_name_of_a_placed_payment_makes_the_open_branches_one_shop()
    {
        var question = Assert.Single(Questions.Group(
            Payments("PAY*GREENMARKET Smit", "Greenmarket Station Amersf"),
            [Payment(9, "GREENMARKET 330 01", -10m).Transaction]));

        Assert.Equal("greenmarket", question.Conditions!.Shop);
    }

    [Theory]
    [InlineData("Voorbeeld Coffee 1", "Voorbeeld Coffee 2", 2)]
    [InlineData("GREENMARKET 330 01", "CCV*GREENMARKET 330 13", 1)]
    [InlineData("CCV*Greenmarket", "SumUp *Greenmarket", 1)]
    [InlineData("Greenmarket 01", "Greenmarket 02", 2)]
    public void Terminals_and_payment_services_do_not_count_as_branches(string one, string other, int branches) =>
        Assert.Equal(branches, Assert.Single(Questions.Group(Payments(one, other))).Branches);

    private static List<OpenPayment> Payments(params string[] names) =>
        names.Select((name, index) => Payment(index + 1, name, -10m - index * 20m)).ToList();

    private static OpenPayment Payment(long id, string name, decimal amount) => new(id, 1, new BankTransaction(
        "NL00TEST0123456789", $"T{id}", Day.AddDays((int)id), amount, "", name, "Pinbetaling", "", null, null));
}
