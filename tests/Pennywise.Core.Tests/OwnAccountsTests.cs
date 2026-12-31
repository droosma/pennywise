namespace Pennywise.Core.Tests;

public sealed class OwnAccountsTests
{
    private const string Own = "NL00TEST0123456789";
    private const string Iban = "NL00TEST0000000007";
    private const string Household = "S. Voorbeeld en N. Voorbeeld";

    private long _next;

    [Fact]
    public void Two_savings_accounts_and_an_IBAN_with_the_same_holder_are_three_guesses()
    {
        var guesses = Suggest(
            Row("1000001", Household, -100m, "Sparen"),
            Row("1000001", Household, -100m, "Sparen"),
            Row("1000001", Household, 40m, "Terug"),
            Row("1000002", Household, -25m, "Dieren Eten"),
            Row(Iban, "s. voorbeeld  en n. voorbeeld", -10m, ""),
            Row("NL00TEST0000000009", "Noor Voorbeeld", -5m, "Cadeau"));

        Assert.Equal(["1000001", "1000002", Iban], guesses.Select(guess => guess.Number));
        var first = guesses[0];
        Assert.Equal((Household, 3, 40m, 200m, AccountKind.Pot, "Sparen"),
            (first.Holder, first.Payments, first.In, first.Out, first.Kind, first.Name));
        Assert.Equal(["Sparen", "Terug"], first.Descriptions);
        Assert.Equal("0007", guesses[2].Name);
    }

    [Theory]
    [InlineData("NL00ZZZ000000000001", null, "Incasso")]
    [InlineData(null, "MND-TEST-001", "Overboeking")]
    [InlineData(null, null, "Incasso")]
    public void A_direct_debit_with_the_name_of_the_household_is_no_guess(string? creditor, string? mandate, string method)
    {
        var debit = Row(Iban, Household, -80m, "Termijn");
        debit = debit with
        {
            Transaction = debit.Transaction with { CreditorId = creditor, Mandate = mandate, Method = method },
        };

        var guesses = Suggest(Row("1000001", Household, -100m, "Sparen"), Row(Iban, Household, -10m, ""), debit);

        Assert.Equal(["1000001"], guesses.Select(guess => guess.Number));
        Assert.Null(OwnAccounts.Describe([debit], [], Iban));
        Assert.Empty(OwnAccounts.Candidates([debit], []));
    }

    [Fact]
    public void The_suggested_name_has_no_code_of_the_bank_and_no_due_date()
    {
        var row = Row("1000001", Household, -100m, "Premie MND-TEST-001 Vvd. 01-12-2026");
        row = row with { Transaction = row.Transaction with { Reference = "MND-TEST-001" } };

        Assert.Equal("Premie", Assert.Single(Suggest(row)).Name);
    }

    [Fact]
    public void A_known_account_is_no_guess_and_its_holder_still_counts()
    {
        StoredTransaction[] rows = [Row("1000001", Household, -100m, "Sparen"), Row(Iban, Household, -10m, "")];

        var guesses = OwnAccounts.Suggest(rows, [new Account(1, "1000001", "Sparen", AccountKind.Pot, "joint")]);

        Assert.Equal([Iban], guesses.Select(guess => guess.Number));
    }

    [Fact]
    public void The_account_with_traffic_both_ways_and_automatic_top_ups_is_the_bills_account()
    {
        var guesses = Suggest(
            Row("1000001", Household, -100m, "Sparen"),
            Row("1000001", Household, 40m, "Sparen"),
            Row("1000002", Household, -100m, "Lasten"),
            Row("1000002", Household, 30m, "Automatisch aanvullen"));

        Assert.Equal([AccountKind.Pot, AccountKind.Bills], guesses.Select(guess => guess.Kind));
    }

    [Fact]
    public void The_bank_with_its_costs_and_a_sender_by_iDEAL_are_no_guess()
    {
        var costs = Row("1000002", Household, -7m, "Kosten");
        costs = costs with { Transaction = costs.Transaction with { Method = "Pakketkosten" } };
        var sender = Row(Iban, Household, 15m, "Tikkie");
        sender = sender with { Transaction = sender.Transaction with { Method = "iDEAL betaling" } };

        var guesses = Suggest(Row("1000001", Household, -100m, "Sparen"), costs, sender);

        Assert.Equal(["1000001"], guesses.Select(guess => guess.Number));
    }

    [Fact]
    public void An_account_that_also_got_money_and_sent_by_iDEAL_is_still_a_guess()
    {
        var sender = Row("1000002", Household, 15m, "Terug");
        sender = sender with { Transaction = sender.Transaction with { Method = "iDEAL betaling" } };

        var guesses = Suggest(Row("1000002", Household, -10m, "Opzij"), sender);

        Assert.Equal(["1000002"], guesses.Select(guess => guess.Number));
    }

    [Fact]
    public void No_second_bills_account_is_guessed()
    {
        StoredTransaction[] rows =
        [
            Row("1000002", Household, -100m, "Lasten"),
            Row("1000002", Household, 30m, "Automatisch aanvullen"),
        ];

        var guesses = OwnAccounts.Suggest(rows, [new Account(1, "1000009", "Vast", AccountKind.Bills, "joint")]);

        Assert.Equal([AccountKind.Pot], guesses.Select(guess => guess.Kind));
    }

    [Fact]
    public void No_bills_account_is_guessed_when_a_joint_account_is_the_bills_account()
    {
        StoredTransaction[] rows =
        [
            Row("1000002", Household, -100m, "Lasten"),
            Row("1000002", Household, 30m, "Automatisch aanvullen"),
        ];

        var guesses = OwnAccounts.Suggest(rows, [new Account(1, "1000009", "Samen", AccountKind.Joint, "joint")], 1);

        Assert.Equal([AccountKind.Pot], guesses.Select(guess => guess.Kind));
    }

    [Fact]
    public void One_person_at_another_bank_is_not_guessed_but_can_be_asked_for()
    {
        StoredTransaction[] rows = [Row("1000001", Household, -100m, "Sparen"), Row(Iban, "Sam Voorbeeld", -10m, "Eigen")];

        Assert.DoesNotContain(OwnAccounts.Suggest(rows, []), guess => guess.Number == Iban);
        Assert.Equal("Eigen", OwnAccounts.Describe(rows, [], "nl00 test 0000 0000 07")!.Name);
    }

    [Theory]
    [InlineData("A00000000", true)]
    [InlineData("A12345", false)]
    [InlineData(Iban, false)]
    public void A_savings_number_of_ING_is_offered_as_an_own_account(string number, bool offered)
    {
        var guesses = Suggest(Row(number, "Oranje spaarrekening", -25m, "holiday"));

        Assert.Equal(offered ? [number] : [], guesses.Select(guess => guess.Number));
    }

    private IReadOnlyList<OwnAccountGuess> Suggest(params StoredTransaction[] rows) => OwnAccounts.Suggest(rows, []);

    private StoredTransaction Row(string counter, string holder, decimal amount, string description)
    {
        var id = ++_next;
        return new StoredTransaction(id, 1, new BankTransaction(
            Own, $"T{id}", new DateOnly(2026, 12, 1), amount, counter, holder, "Overboeking", description, null, null));
    }
}
