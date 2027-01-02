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
        return new Naming(BankWords.Household([.. persons, "Sam Voorbeeld"], Own, rows))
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
    [InlineData("pizza van A. de Wit eo B. de Wit", 12.50, "Pizza", "paid your request")]
    [InlineData("Van A. de Wit eo B. de Wit", 12.50, "A. de Wit eo B. de Wit", "paid your request")]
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

    [Theory]
    [InlineData("Rente en aflossing lening")]
    [InlineData("Interest and repayment of the loan")]
    public void A_payment_to_a_bank_that_says_more_than_interest_is_named_after_its_description(string description)
    {
        var row = Row("Voorbeeldbank", description, -250m, Bank);

        Assert.Equal(description, Names([row]).Of(row).Title);
    }

    [Theory]
    [InlineData("Rente")]
    [InlineData("Creditrente over december 2026")]
    [InlineData("Spaarrente 4e kwartaal 2026")]
    [InlineData("Rente periode 01-10-2026 t/m 31-12-2026")]
    public void A_payment_that_says_only_interest_and_a_period_is_called_interest(string description)
    {
        var row = Row("Voorbeeldbank", description, 4.12m, Bank);

        Assert.Equal("Interest", Names([row]).Of(row).Title);
    }

    [Theory]
    [InlineData("VOORBEELDBANK", "deposit", true)]
    [InlineData("AAB INZ TIKKIE", "deposit", true)]
    [InlineData("VOORBEELDBANK", "answer", false)]
    public void The_shared_account_of_a_payment_service_never_becomes_familiar(string service, string how, bool placed)
    {
        var deposit = Row(service, "Deposit", 600m, Bank);
        var request = Row(service, "pizza van R. de Vries", 12.50m, Bank);
        PlacedPart[] parts = placed ? [new PlacedPart(600m, null, null, null, null, null, DepositPerson: "Kim")] : [];
        var familiar = FamiliarAccounts.Find(["Kim"], [], Own,
            [new Payment(1, 1, deposit, parts), new Payment(2, 1, request, [])],
            how == "answer" ? [new PersonAccount(Bank, "Kim")] : [], new Dictionary<string, string>());
        var naming = new Naming(["Kim"]) { Own = Own, Familiar = familiar };

        var read = naming.Of(request);

        Assert.Equal(("R. de Vries", ""), (read.Title, read.Account));
        Assert.Empty(familiar.All);
    }

    [Theory]
    [InlineData("A de Jong")]
    [InlineData("A van den Berg")]
    [InlineData("K VOORBEELD")]
    [InlineData("K DE VRIES")]
    public void An_account_of_a_person_in_each_spelling_is_offered_when_it_is_seen_often(string holder)
    {
        var rows = Enumerable.Range(0, 3).Select(_ => Row(holder, "", counter: Stranger)).ToList();

        var unknown = Names(rows).Familiar.Unknown;

        Assert.Equal(holder, Assert.Single(unknown).Holder);
    }

    [Theory]
    [InlineData("Piano lesson", "Birthday present", "To Anne")]
    [InlineData("Piano lesson", "Piano lesson", "Piano lesson")]
    public void A_question_to_a_familiar_account_has_a_title_that_fits_all_its_payments(
        string first, string second, string title)
    {
        var rows = new[] { first, second }.Select(description => Row("Mw A de Jong", description, counter: Stranger)).ToList();
        var question = Assert.Single(Questions.Group(rows.Select((row, index) => new OpenPayment(index + 1, 1, row))));

        var read = Names(rows, (Stranger, "Anne")).Of(question);

        Assert.Equal((title, "Anne"), (read.Title, read.Account));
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
    [InlineData("Voorbeeldbank Bakery")]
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
    [InlineData("PayPal (Europe) S.à r.l. et Cie, S.C.A.")]
    [InlineData("PayPal (Europe) S.a.r.l. et Cie, S.C.A.")]
    [InlineData("AAB RETAIL INZ TIKKIE")]
    [InlineData("Revolut Bank UAB")]
    [InlineData("N26 Bank")]
    [InlineData("Van Lanschot Kempen N.V.")]
    [InlineData("NIBC Bank N.V.")]
    [InlineData("PayPal Europe S a r l et Cie SCA")]
    [InlineData("PayPal (Europe) Sàrl")]
    [InlineData("Mollie B.V.")]
    [InlineData("Adyen N V")]
    [InlineData("Buckaroo, [BV]")]
    [InlineData("PayPal Ltd.")]
    [InlineData("Coöperatieve Rabobank U.A.")]
    [InlineData("Rabobank U.A.")]
    [InlineData("Coöperatie Rabobank U.A.")]
    [InlineData("de Volksbank N.V.")]
    [InlineData("Triodos Bank N.V.")]
    [InlineData("Koninklijke ING Bank N.V.")]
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

    [Theory]
    [InlineData("K. Voorbeeld - de Boer", "Lamp for the hall", -25, "Lamp for the hall", "→")]
    [InlineData("Mw K. Voorbeeld - de B", "Lamp for the hall", 25, "Lamp for the hall", "←")]
    [InlineData("K VOORBEELD-DE BOER", "", -25, "To Kim", "→")]
    [InlineData("K. Voorbeeld", "", 25, "From Kim", "←")]
    public void Another_account_with_the_holder_of_a_familiar_account_has_the_same_label(
        string holder, string description, double amount, string title, string arrow)
    {
        var known = Row("K. Voorbeeld - de Boer", "Groceries");
        var second = Row(holder, description, (decimal)amount, Stranger);

        var naming = Names([known, second]);
        var read = naming.Of(second);

        Assert.Equal((title, "Kim", arrow), (read.Title, read.Account, read.Arrow));
        Assert.Contains(naming.Familiar.All, account => account is { Number: Stranger, Name: "Kim" });
    }

    [Theory]
    [InlineData(Kim, "Partner", "Partner")]
    [InlineData(Stranger, "Savings of Kim", "Savings of Kim")]
    public void Another_account_of_a_familiar_holder_follows_a_new_name(string number, string name, string label)
    {
        var known = Row("K. Voorbeeld - de Boer", "Groceries");
        var second = Row("K. Voorbeeld - de Boer", "Lamp", counter: Stranger);

        var read = Names([known, second], (number, name)).Of(second);

        Assert.Equal((label, "Kim"), (read.Account, read.Person));
    }

    [Fact]
    public void A_collection_with_the_holder_of_a_familiar_account_does_not_make_its_number_familiar()
    {
        var known = Row("K. Voorbeeld - de Boer", "Groceries");
        var collected = Row("K. Voorbeeld - de Boer", "Rent", counter: Stranger, creditor: "NL00ZZZ000000000000");

        Assert.Null(Names([known, collected]).Familiar.Of(Stranger));
    }

    [Fact]
    public void A_name_that_fits_two_persons_of_the_household_gets_no_person()
    {
        var row = Row("Mw S Voorbeeld", "Lamp", counter: Stranger);

        var familiar = FamiliarAccounts.Find(["Sam", "Sophie"], ["Sam Voorbeeld", "Sophie Voorbeeld"], Own,
            [new Payment(1, 1, row, [])], [], new Dictionary<string, string>());

        Assert.Null(familiar.Of(Stranger));
    }

    [Theory]
    [InlineData("K. Voorbeeld", "K. Voorbeeld - de Boer")]
    [InlineData("K. Voorbeeld - de Boer", "K. Voorbeeld")]
    public void A_holder_with_and_without_the_second_surname_is_one_person_in_both_directions(string known, string other)
    {
        var first = Row(known, "Groceries");
        var second = Row(other, "Lamp for the hall", counter: Stranger);
        var request = Row("VOORBEELDBANK", $"pizza van {other}", 12.50m, Bank);
        var names = Names([first, second, request]);

        Assert.Equal("Kim", names.Of(second).Account);
        Assert.Equal("Kim", names.Of(request).Account);
    }

    [Fact]
    public void A_request_of_a_name_that_fits_two_persons_gets_none_of_them()
    {
        var kim = Row("K. Voorbeeld", "Groceries");
        var karel = Row("K. Voorbeeld", "Groceries", counter: Stranger);
        var request = Row("VOORBEELDBANK", "pizza van K. Voorbeeld", 12.50m, Bank);
        var payments = new[] { kim, karel, request }.Select((row, index) => new Payment(index + 1, 1, row, [])).ToList();
        var names = new Naming(["Kim", "Karel"])
        {
            Own = Own,
            Familiar = FamiliarAccounts.Find(["Kim", "Karel"], [], Own, payments,
                [new PersonAccount(Kim, "Kim"), new PersonAccount(Stranger, "Karel")], new Dictionary<string, string>()),
        };

        var read = names.Of(request);

        Assert.Equal(("K. Voorbeeld", "", ""), (read.Title, read.Account, read.Arrow));
    }

    [Theory]
    [InlineData("", "", "K. Voorbeeld - de Boer")]
    [InlineData("", "Partner", "Partner")]
    [InlineData("Lamp for the hall", "", "Lamp for the hall")]
    public void The_other_side_of_a_payment_is_never_named_with_to_or_from(string description, string given, string other)
    {
        var row = Row("K. Voorbeeld - de Boer", description);
        var names = given.Length > 0 ? Names([row], (Kim, given)) : Names([row]);

        Assert.Equal(other, names.OtherSide(row));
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

    [Theory]
    [InlineData("pizza van S. Voorbeeld", -12.50, "Pizza", "Sam", "→")]
    [InlineData("Hypotheek van S. Voorbeeld", 12.50, "Hypotheek", "Sam", "←")]
    [InlineData("Van S. Voorbeeld", -12.50, "To Sam", "Sam", "→")]
    [InlineData("Van S. Voorbeeld", 12.50, "From Sam", "Sam", "←")]
    [InlineData("pizza van A. de Wit eo S. Voorbeeld", 12.50, "Pizza", "Sam", "←")]
    [InlineData("pizza van K. Voorbeeld - de Boer", 12.50, "Pizza", "Kim", "←")]
    public void A_request_of_somebody_of_the_household_is_named_after_its_reason(
        string description, double amount, string title, string label, string arrow)
    {
        var known = Row("K. Voorbeeld - de Boer", "Groceries");
        var row = Row("VOORBEELDBANK", description, (decimal)amount, Bank);

        var read = Names([known, row]).Of(row);

        Assert.Equal((title, label, arrow), (read.Title, read.Account, read.Arrow));
    }

    [Theory]
    [InlineData("van CHM Voorbeeld", "C.H.M. Voorbeeld")]
    [InlineData("van CHM VOORBEELD", "C.H.M. Voorbeeld")]
    [InlineData("van VOORBEELD E K M C", "E.K.M.C. Voorbeeld")]
    [InlineData("van BB VOORBEELD", "B.B. Voorbeeld")]
    public void All_that_follows_van_at_the_start_is_the_person_in_ordinary_letters(string description, string person)
    {
        var row = Row("Testbank", description, 12.50m, Bank);

        var read = new Naming([]).Of(row);

        Assert.Equal((person, "paid your request"), (read.Title, read.Line));
    }

    [Theory]
    [InlineData("veel friet van Mw S van Voorbeeld-Bakker,Hr MA van Voorbeeld")]
    [InlineData("veel friet van Mw S van Voorbeeld-Bakker van der Lange-Achternaam")]
    public void A_reason_with_a_long_person_or_two_persons_is_the_title(string description)
    {
        var row = Row("Testbank", description, 12.50m, Bank);

        var read = new Naming([]).Of(row);

        Assert.Equal("Veel friet", read.Title);
        Assert.StartsWith("Mw S van Voorbeeld-Bakker", read.Account);
        Assert.Equal("paid your request", read.Line);
    }

    [Theory]
    [InlineData("PayPal (Europe) S.a r.l. et Cie, S.C.A.", Bank)]
    [InlineData("Hr S Voorbeeld", Stranger)]
    [InlineData("S. Voorbeeld", Bank)]
    public void Only_numbers_and_the_name_of_a_payment_service_give_the_service_as_title(string name, string counter)
    {
        var row = Row(name, "1234567890123/PAYPAL, 1234567890123", counter: counter);

        Assert.Equal("PayPal", Names([row]).Of(row).Title);
    }

    [Theory]
    [InlineData("pizza van Mw de Jong", "Mw de Jong")]
    [InlineData("pizza van Piet Jansen", "Piet Jansen")]
    public void A_person_has_a_title_or_a_second_name_when_there_is_no_initial(string description, string person)
    {
        var row = Row("Voorbeeldbank", description, 12.50m, Bank);

        Assert.Equal(person, Names([row]).Of(row).Title);
    }

    [Theory]
    [InlineData("Diner van maandag", "Cadeau van Oma", 2)]
    [InlineData("Lidmaatschap november", "Lidmaatschap december", 1)]
    public void Payments_of_a_bank_are_one_question_only_with_the_same_words(string first, string second, int count)
    {
        var questions = Questions.Group(Open(first, second));

        Assert.Equal(count, questions.Count);
    }

    [Theory]
    [InlineData("Lidmaatschap november", "Lidmaatschap december", "Lidmaatschap", "")]
    [InlineData("pizza van R. de Vries", "cinema van R. de Vries", "R. de Vries", "paid your request")]
    public void A_question_of_a_bank_shows_only_what_all_its_payments_say(
        string first, string second, string title, string line)
    {
        var open = Open(first, second);
        var question = Assert.Single(Questions.Group(open));

        var read = Names(open.Select(payment => payment.Transaction).ToList()).Of(question);

        Assert.Equal((title, line), (read.Title, read.Line));
    }

    [Fact]
    public void A_question_without_a_common_title_has_the_name_at_the_bank()
    {
        var open = Open("Diner van maandag", "Cadeau van Oma");
        var question = new Question(open, null);

        var read = Names(open.Select(payment => payment.Transaction).ToList()).Of(question);

        Assert.Equal(("Voorbeeldbank", ""), (read.Title, read.Line));
    }

    [Fact]
    public void One_row_with_a_member_name_does_not_make_a_shared_account_familiar()
    {
        var request = Row("VOORBEELDBANK", "pizza van R. de Vries", 12.50m, Bank);
        var member = Row("Hr S Voorbeeld", "Deposit", 12.50m, Bank);

        var naming = Names([request, member]);

        Assert.Equal(("R. de Vries", ""), (naming.Of(request).Title, naming.Of(request).Account));
    }

    [Fact]
    public void A_stranger_whose_name_starts_the_surname_keeps_their_own_name()
    {
        var known = Row("K. Vossen", "Groceries");
        var stranger = Row("K. Vos", "Bicycle", counter: Stranger);

        var read = Names([known, stranger], (Kim, "Partner")).Of(stranger);

        Assert.Equal("K. Vos", read.Title);
    }

    [Theory]
    [InlineData("VOORBEELDBANK", "pizza van R. de Vries", "R. de Vries", "")]
    [InlineData("VOORBEELDBANK", "Van R. de Vries", "R. de Vries", "")]
    [InlineData("VOORBEELDBANK", "van CHM Voorbeeld", "C.H.M. Voorbeeld", "")]
    [InlineData("VOORBEELDBANK", "van CHM VOORBEELD", "C.H.M. Voorbeeld", "")]
    [InlineData("VOORBEELDBANK", "van VOORBEELD E K M C", "E.K.M.C. Voorbeeld", "")]
    [InlineData("VOORBEELDBANK", "van BB VOORBEELD", "B.B. Voorbeeld", "")]
    [InlineData("VOORBEELDBANK", "van P. de Voorbeeld", "P. de Voorbeeld", "")]
    [InlineData("VOORBEELDBANK", "van Mw de Jong", "Mw de Jong", "")]
    [InlineData("VOORBEELDBANK", "Van A. de Wit eo B. de Wit", "A. de Wit eo B. de Wit", "")]
    [InlineData("VOORBEELDBANK", "Van Gogh museum van J. Voorbeeld", "Van Gogh museum", "J. Voorbeeld")]
    [InlineData("VOORBEELDBANK", "Van harte gefeliciteerd", "Van harte gefeliciteerd", "")]
    [InlineData("VOORBEELDBANK", "VAN JAN DE VRIES", "Van jan de vries", "")]
    [InlineData("VOORBEELDBANK", "Diner van maandag", "Diner van maandag", "")]
    [InlineData("VOORBEELDBANK", "Cadeau van Oma", "Cadeau van Oma", "")]
    [InlineData("VOORBEELDBANK", "cadeau van oma van J. van den Berg", "J. van den Berg", "")]
    [InlineData("VOORBEELDBANK", "pizza van Piet Jansen", "Piet Jansen", "")]
    [InlineData("VOORBEELDBANK", "Cadeau van Oma van Piet Jansen", "Piet Jansen", "")]
    [InlineData("VOORBEELDBANK", "pizza van K. van Voorbeeld Bakker", "K. van Voorbeeld Bakker", "")]
    [InlineData("VOORBEELDBANK", "pizza van Jan van den Berg", "Jan van den Berg", "")]
    [InlineData("VOORBEELDBANK", "pizza van A. de Wit eo B. de Wit", "Pizza", "A. de Wit")]
    [InlineData("VOORBEELDBANK", "veel friet van Mw S van Voorbeeld-Bakker,Hr MA van Voorbeeld", "Veel friet",
        "Mw S van Voorbeeld-Bakker")]
    [InlineData("VOORBEELDBANK", "R de VriesNL00TEST012345678900012345pizzaNL00TEST0987654321", "R de Vries", "")]
    [InlineData("VOORBEELDBANK", "pizza van S. Voorbeeld", "Pizza", "Sam")]
    [InlineData("VOORBEELDBANK", "Van S. Voorbeeld", "From Sam", "Sam")]
    [InlineData("PayPal (Europe) S.a r.l. et Cie, S.C.A.", "1234567890123/PAYPAL, 1234567890123", "PayPal", "")]
    [InlineData("S. Voorbeeld", "1234567890123/PAYPAL, 1234567890123", "PayPal", "Sam")]
    [InlineData("Voorbeeldbank", "000123456", "Voorbeeldbank", "")]
    [InlineData("Revolut Bank UAB", "Cadeau", "Cadeau", "")]
    [InlineData("N26", "Cadeau", "Cadeau", "")]
    [InlineData("Van Lanschot", "Cadeau", "Cadeau", "")]
    [InlineData("NIBC", "Cadeau", "Cadeau", "")]
    public void Each_spelling_of_a_bank_has_this_title_and_label(
        string name, string description, string title, string label)
    {
        var row = Row(name, description, 12.50m, Bank);

        var read = Names([row]).Of(row);

        Assert.Equal((title, label), (read.Title, read.Account));
    }

    [Theory]
    [InlineData("Autoverzekering", "Woonverzekering", "NL00ZZZ000000000000", 2, "Autoverzekering")]
    [InlineData("Premie auto", "Premie woning", "NL00ZZZ000000000000", 2, "Premie auto")]
    public void Direct_debits_in_the_name_of_the_household_stay_apart_by_their_words(
        string first, string second, string creditor, int count, string title)
    {
        var open = Collections(first, second, creditor);

        var questions = Questions.Group(open);

        Assert.Equal(count, questions.Count);
        var naming = Names(open.Select(payment => payment.Transaction).ToList());
        Assert.Contains(title, questions.Select(question => naming.Of(question).Title));
    }

    [Theory]
    [InlineData("Autoverzekering", "Woonverzekering", "Direct debit")]
    [InlineData("Premie auto", "Premie woning", "Premie")]
    [InlineData("Auto Voorbeeld", "Woning Voorbeeld", "Direct debit")]
    public void A_question_with_different_words_is_never_named_after_the_household(
        string first, string second, string title)
    {
        var open = Collections(first, second, "NL00ZZZ000000000000");

        var read = Names(open.Select(payment => payment.Transaction).ToList()).Of(new Question(open, null));

        Assert.Equal((title, ""), (read.Title, read.Below));
    }

    [Fact]
    public void A_question_without_a_common_line_shows_no_line()
    {
        var open = Open("pizza van A. de Wit eo B. de Wit", "cinema van A. de Wit eo B. de Wit");
        var question = new Question(open, null);

        var read = Names(open.Select(payment => payment.Transaction).ToList()).Of(question);

        Assert.False(read.ShowsLine && read.Line.Length == 0);
    }

    private static List<OpenPayment> Collections(string first, string second, string creditor) => new[] { first, second }
        .Select((description, index) => new OpenPayment(
            index + 1, 1, Row("S. Voorbeeld", description, counter: Stranger, creditor: creditor)))
        .ToList();

    private static List<OpenPayment> Open(params string[] descriptions) => descriptions
        .Select((description, index) => new OpenPayment(index + 1, 1, Row("Voorbeeldbank", description, 25m, Bank)))
        .ToList();

    [Theory]
    [InlineData("Autoverzekering", "Woonverzekering")]
    [InlineData("Premie", "Premie woning")]
    [InlineData("Diner van maandag", "Cadeau van Oma")]
    [InlineData("000123456", "Cadeau van Oma")]
    [InlineData("Rente november", "Kosten november")]
    public void The_offered_rule_of_a_question_fits_no_payment_of_another_question(string first, string second)
    {
        var bank = Questions.Group(Open(first, second));
        var collected = Questions.Group(Collections(first, second, "NL00ZZZ000000000000"));

        AssertRulesStayInTheirQuestion(bank);
        AssertRulesStayInTheirQuestion(collected);
    }

    [Theory]
    [InlineData("Lidmaatschap november", "Lidmaatschap december", "Lidmaatschap")]
    [InlineData("Creditrente november", "Creditrente december", "Creditrente")]
    public void The_offered_rule_of_a_bank_holds_the_words_of_its_question(string first, string second, string words)
    {
        var question = Assert.Single(Questions.Group(Open(first, second)));

        Assert.Equal(words, question.Conditions?.TextContains, ignoreCase: true);
    }

    [Fact]
    public void No_offered_rule_of_a_made_up_household_fits_a_payment_of_another_question()
    {
        string[] names = ["Voorbeeldbank", "S. Voorbeeld", "Voorbeeld Water", "Voorbeeld", ""];
        string[] texts = ["Premie", "Premie auto", "Premie woning", "Rente", "Cadeau", "000123456", "pizza van R. de Vries"];
        string[] accounts = [Bank, Stranger, ""];
        string?[] creditors = [null, "NL00ZZZ000000000000"];
        var random = new Random(292);

        for (var round = 0; round < 200; round++)
        {
            var open = Enumerable.Range(1, 12)
                .Select(id => new OpenPayment(id, 1, Row(
                    names[random.Next(names.Length)], texts[random.Next(texts.Length)],
                    counter: accounts[random.Next(accounts.Length)], creditor: creditors[random.Next(creditors.Length)])))
                .ToList();

            AssertRulesStayInTheirQuestion(Questions.Group(open));
        }
    }

    private static void AssertRulesStayInTheirQuestion(IReadOnlyList<Question> questions)
    {
        var offered = questions.Where(question => question.Conditions is not null);
        Assert.All(offered, question => Assert.All(
            questions.Where(other => other != question).SelectMany(other => other.Payments),
            payment => Assert.Null(Rules.Match(
                payment.Transaction, [], [question.Conditions! with { Id = 1 }]))));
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
