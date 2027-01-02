namespace Pennywise.Core.Tests;

public class NamingTests
{
    private const string Joint = "NL00TEST0000000001";
    private const string Savings = "1000001";
    private const string Kim = "NL00TEST0000000233";
    private const string Stranger = "NL00TEST0000000999";
    private const string Bank = "NL00TEST0000000555";

    private static readonly IReadOnlyList<Account> Own =
    [
        new(1, Joint, "Joint account", AccountKind.Joint, "joint"),
        new(2, Savings, "Savings for bills", AccountKind.Bills, "joint"),
    ];

    private static BankTransaction Row(
        string name, string description, decimal amount = -25m, string counter = Kim, string account = Joint,
        string? creditor = null) =>
        new(account, "R1", new DateOnly(2026, 12, 1), amount, counter, name, "Overboeking", description, null, creditor);

    private static Naming Names(IReadOnlyList<BankTransaction> rows, params (string Number, string Name)[] given)
    {
        var payments = rows.Select((row, index) => new Payment(index + 1, 1, row, [])).ToList();
        string[] persons = ["Sam", "Kim"];
        return new Naming(BankWords.Household(persons, Own, rows))
        {
            Own = Own,
            Familiar = FamiliarAccounts.Find(persons, ["Sam Voorbeeld"], Own, payments,
                [new PersonAccount(Kim, "Kim")], given.ToDictionary(one => one.Number, one => one.Name)),
        };
    }

    [Theory]
    [InlineData("Supermarket", -43.10, "Supermarket", "→")]
    [InlineData("Supermarket", 43.10, "Supermarket", "←")]
    [InlineData("", -25, "To Kim", "→")]
    [InlineData("", 25, "From Kim", "←")]
    [InlineData("K. Voorbeeld - de Boer", -25, "To Kim", "→")]
    [InlineData("20261201 000123456", -25, "To Kim", "→")]
    public void Money_to_or_from_a_familiar_account_is_named_after_its_description(
        string description, double amount, string title, string arrow)
    {
        var row = Row("K. Voorbeeld - de Boer", description, (decimal)amount);

        var read = Names([row]).Of(row);

        Assert.Equal((title, "Kim", arrow), (read.Title, read.Account, read.Arrow));
    }

    [Theory]
    [InlineData("K. Voorbeeld - de Boer")]
    [InlineData("K VOORBEELD-DE BOER")]
    [InlineData("Mw K. Voorbeeld - de B")]
    [InlineData("K. Voorbeeld")]
    public void The_name_at_the_bank_of_a_familiar_account_is_a_name_of_the_household_in_each_spelling(string spelled)
    {
        var known = Row("K. Voorbeeld - de Boer", "Groceries");
        var card = Row(spelled, "Lamp for the hall", counter: "");

        var read = Names([known, card]).Of(card);

        Assert.Equal("Lamp for the hall", read.Title);
    }

    [Fact]
    public void A_stranger_with_the_same_surname_keeps_their_own_name()
    {
        var known = Row("K. Voorbeeld - de Boer", "Groceries");
        var stranger = Row("P. Voorbeeld", "Bicycle", counter: Stranger);

        var read = Names([known, stranger]).Of(stranger);

        Assert.Equal(("P. Voorbeeld", "Bicycle", ""), (read.Title, read.Line, read.Account));
    }

    [Theory]
    [InlineData("pizza van R. de Vries", 12.50, "R. de Vries", "paid your request · pizza")]
    [InlineData("pizza van R. de Vries", -12.50, "R. de Vries", "you paid a request · pizza")]
    [InlineData("Van R. de Vries", 12.50, "R. de Vries", "paid your request")]
    [InlineData("pizza van A. de Wit eo B. de Wit", 12.50, "A. de Wit eo B. de Wit", "paid your request · pizza")]
    [InlineData("cadeau van oma van J. van den Berg", 12.50, "J. van den Berg", "paid your request · cadeau van oma")]
    [InlineData("R de VriesNL00TEST012345678900012345pizzaNL00TEST0987654321", 12.50, "R de Vries",
        "paid your request · pizza")]
    public void A_payment_request_is_named_after_the_person(string description, double amount, string title, string line)
    {
        var row = Row("VOORBEELDBANK", description, (decimal)amount, Bank);

        var read = Names([row]).Of(row);

        Assert.Equal((title, line), (read.Title, read.Line));
    }

    [Theory]
    [InlineData("Diner van maandag", "Diner van maandag")]
    [InlineData("Cadeau van Oma", "Cadeau van Oma")]
    [InlineData("Costs of the payment package", "Costs of the payment package")]
    [InlineData("000123456", "Voorbeeldbank")]
    public void A_bank_is_only_the_title_when_the_description_says_nothing(string description, string title)
    {
        var row = Row("Voorbeeldbank", description, counter: Bank);

        Assert.Equal(title, Names([row]).Of(row).Title);
    }

    [Fact]
    public void Interest_of_the_bank_has_the_own_account_on_the_line_below()
    {
        var row = Row("Voorbeeldbank", "Rente december", 4.12m, "", Savings);

        var read = Names([row]).Of(row);

        Assert.Equal(("Interest", "Savings for bills"), (read.Title, read.Line));
    }

    [Fact]
    public void A_familiar_account_can_be_named_renamed_and_forgotten()
    {
        var rows = Enumerable.Range(0, 3).Select(_ => Row("Mw A de Jong", "", counter: Stranger)).ToList();

        var unknown = Names(rows);
        var named = Names(rows, (Stranger, "Anne"));
        var renamed = Names(rows, (Stranger, "Anne de Jong"));

        Assert.Equal(new UnknownAccount(Stranger, "Mw A de Jong", 3), Assert.Single(unknown.Familiar.Unknown));
        Assert.Equal("Mw A de Jong", unknown.Of(rows[0]).Title);
        Assert.Equal("To Anne", named.Of(rows[0]).Title);
        Assert.Empty(named.Familiar.Unknown);
        Assert.Equal("To Anne de Jong", renamed.Of(rows[0]).Title);
        Assert.Equal("Mw A de Jong", Names(rows).Of(rows[0]).Title);
    }

    [Theory]
    [InlineData("Bakkerij Voorbeeld via Mollie")]
    [InlineData("Stichting Voedselbank Voorbeeld")]
    [InlineData("P. van der Bank")]
    [InlineData("Webshop Voorbeeld via PayPal")]
    public void A_name_that_only_holds_a_bank_word_stays_the_title(string name)
    {
        var row = Row(name, "Bestelling", counter: Stranger);

        var read = Names([row]).Of(row);

        Assert.Equal((name, "Bestelling"), (read.Title, read.Line));
    }

    [Theory]
    [InlineData("VOORBEELDBANK")]
    [InlineData("ING Bank N.V.")]
    [InlineData("Ing Bank")]
    [InlineData("ABN AMRO Bank NV")]
    [InlineData("Rabo Betaalverzoek")]
    [InlineData("AAB INZ TIKKIE")]
    [InlineData("Stichting Mollie Payments")]
    [InlineData("PayPal (Europe) S.a r.l. et Cie S.C.A.")]
    public void The_whole_name_of_a_bank_or_a_payment_service_is_a_bank(string name) =>
        Assert.True(BankWords.IsBank(name));

    [Fact]
    public void A_person_with_the_surname_Bank_can_be_recognised_and_named()
    {
        var rows = Enumerable.Range(0, 3).Select(_ => Row("P. van der Bank", "", counter: Stranger)).ToList();

        var unknown = Names(rows);

        Assert.Equal(new UnknownAccount(Stranger, "P. van der Bank", 3), Assert.Single(unknown.Familiar.Unknown));
        Assert.True(FamiliarAccounts.CanBeNamed(rows[0], Own));
        Assert.Equal("To Piet", Names(rows, (Stranger, "Piet")).Of(rows[0]).Title);
    }

    [Fact]
    public void A_name_of_the_user_for_an_own_account_with_a_balance_is_not_used()
    {
        var row = Row("Somebody", "", counter: Savings);

        var naming = Names([row], (Savings, "Old label"));

        Assert.Equal("Savings for bills", naming.Of(row).Account);
        Assert.Null(naming.Familiar.Of(Savings));
        Assert.Empty(naming.Familiar.All);
    }

    [Fact]
    public void A_name_of_the_user_does_not_make_the_same_holder_on_another_account_the_household()
    {
        var named = Row("Mw A de Jong", "", counter: Stranger);
        var other = Row("A. de Jong", "Piano lesson", counter: "NL00TEST0000000777");

        var read = Names([named, other], (Stranger, "Anne")).Of(other);

        Assert.Equal(("A. de Jong", "Piano lesson", ""), (read.Title, read.Line, read.Account));
    }

    [Fact]
    public void A_number_with_the_name_of_somebody_of_the_household_is_familiar()
    {
        var row = Row("Hr S Voorbeeld", "Lamp for the hall", counter: Stranger);

        var read = Names([row]).Of(row);

        Assert.Equal(("Lamp for the hall", "Sam"), (read.Title, read.Account));
    }

    [Fact]
    public void A_name_that_the_user_gave_goes_before_the_description()
    {
        var row = Row("K. Voorbeeld - de Boer", "Supermarket");
        var naming = Names([row]) with
        {
            Parties = new PartyNames(new Dictionary<string, string> { [Kim] = "Weekly shopping" }, [row]),
        };

        var read = naming.Of(row);

        Assert.Equal(("Weekly shopping", "Supermarket", "Kim"), (read.Title, read.Line, read.Account));
    }

    [Fact]
    public void Requests_of_different_persons_are_not_one_question_and_offer_no_rule()
    {
        var open = new[] { "pizza van R. de Vries", "pizza van J. Bakker" }
            .Select((description, index) => new OpenPayment(index + 1, 1, Row("Voorbeeldbank", description, 12.50m, Bank)))
            .ToList();

        var questions = Questions.Group(open);

        Assert.Equal(2, questions.Count);
        Assert.All(questions, question => Assert.Null(question.Conditions));
    }

    [Fact]
    public void Search_finds_the_new_name_the_name_at_the_bank_and_the_person()
    {
        var row = Row("K. Voorbeeld - de Boer", "Supermarket");
        var naming = Names([row], (Kim, "Partner"));

        foreach (var search in new[] { "Supermarket", "Partner", "de Boer", "Kim" })
            Assert.Single(PaymentList.Of([new Payment(1, 1, row, [])], new PaymentFilter(Search: search), naming).Rows);
    }
}
