namespace Pennywise.Core.Tests;

public sealed class BankWordsTests
{
    private const string Creditor = "NL00ZZZ000000000000";

    private static readonly string[] Household = ["Sam Voorbeeld", "Noor"];

    [Theory]
    [InlineData("KENMERK 1000001 Diverse verzekeringen Verzamelnr. 1000002 Vvd. 01-12-2026 TST01122026",
        "Diverse verzekeringen", "due 1 December")]
    [InlineData("Factuurnr: 12 AB3 Klantnr 99 Premie water", "Premie water", "")]
    [InlineData("PREMIE 1234 AB Voorbeeldstad BTW 21% € 3,47 A1B2C3", "Premie Voorbeeldstad", "")]
    [InlineData("Incassant ID NL00ZZZ000000000000 Machtiging MND-TEST-001", "Direct debit of NL00ZZZ000000000000", "")]
    [InlineData("1000001 / 2000002", "Direct debit of NL00ZZZ000000000000", "")]
    public void A_direct_debit_of_the_household_is_named_after_its_words(string text, string title, string line)
    {
        var read = BankWords.Of(DirectDebit("S. Voorbeeld", text), null, Household);

        Assert.Equal((title, line, text), (read.Title, read.Line, read.Original));
    }

    [Theory]
    [InlineData("Sam Voorbeeld", "Water")]
    [InlineData("Hr S Voorbeeld en Noor", "Water")]
    [InlineData("Voorbeeld", "Voorbeeld")]
    [InlineData("Voorbeeld Water", "Voorbeeld Water")]
    public void Only_the_name_of_somebody_of_the_household_is_replaced(string name, string title) =>
        Assert.Equal(title, BankWords.Of(DirectDebit(name, "Water"), null, Household).Title);

    [Fact]
    public void A_shop_keeps_its_name_and_the_words_are_the_line()
    {
        var read = BankWords.Of(DirectDebit("Voorbeeld Markt", "Boodschappen 1000001"), null, Household);

        Assert.Equal(("Voorbeeld Markt", "Boodschappen"), (read.Title, read.Line));
    }

    [Fact]
    public void A_long_title_and_line_are_cut_at_a_word()
    {
        var words = string.Join(' ', Enumerable.Repeat("verzekering", 12));

        var read = BankWords.Of(DirectDebit("S. Voorbeeld", words), null, Household);

        Assert.Equal(string.Join(' ', Enumerable.Repeat("verzekering", 3)), read.Title[0..1].ToLowerInvariant() + read.Title[1..]);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("verzekering", 6)), read.Line);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(6)]
    public void A_long_line_keeps_the_whole_due_date(int repeats)
    {
        var words = string.Join(' ', Enumerable.Repeat("verzekering", repeats));
        var payment = DirectDebit("Voorbeeld Water", $"{words} Vvd. 01-12-2026");
        var line = $"Verzekering {string.Join(' ', Enumerable.Repeat("verzekering", 4))}, due 1 December";

        Assert.Equal(line, BankWords.Of(payment, null, Household).Line);
        Assert.Equal(line, BankWords.ShortWords(payment));
    }

    [Fact]
    public void A_long_creditor_id_stays_whole_in_the_title()
    {
        const string creditor = "XX00ZZZ0000000000000000000000000000";

        var read = BankWords.Of(DirectDebit("S. Voorbeeld", "1000001") with { CreditorId = creditor }, null, Household);

        Assert.Equal($"Direct debit of {creditor}", read.Title);
    }

    [Fact]
    public void A_given_name_is_the_title_and_the_words_stay_in_the_line()
    {
        var read = BankWords.Of(DirectDebit("S. Voorbeeld", "Premie Vvd. 01-03-2026"), "Insurance package", Household);

        Assert.Equal(("Insurance package", "Premie, due 1 March"), (read.Title, read.Line));
    }

    [Theory]
    [InlineData("MND-A", "MND-A-JAN", "Premie MND-A-JAN", "Premie")]
    [InlineData("MND-TEST-001", "HUUR", "Huurtoeslag HUUR", "Huurtoeslag")]
    public void The_longest_code_is_taken_out_first_and_only_as_a_whole_word(
        string mandate, string reference, string text, string words)
    {
        var payment = DirectDebit("Voorbeeld Water", text) with { Mandate = mandate, Reference = reference };

        Assert.Equal(words, BankWords.Words(payment));
        Assert.Equal(words, BankWords.WithoutCodes(text, BankWords.Codes(payment)));
    }

    [Fact]
    public void A_company_is_known_by_its_creditor_id_and_else_by_its_account()
    {
        var debit = DirectDebit("Voorbeeld Water", "Water");

        Assert.Equal($"creditor:{Creditor}", BankWords.PartyKey(debit));
        Assert.Equal("account:NL00TEST0000000002", BankWords.PartyKey(debit with { CreditorId = null }));
        Assert.Null(BankWords.PartyKey(debit with { CreditorId = null, CounterAccount = "" }));
    }

    [Theory]
    [InlineData("KENMERK 1000001", "")]
    [InlineData("BOX 12 KENMERK 1000001", "BOX 12")]
    [InlineData("Polisnr 1000001 Home", "Home")]
    [InlineData("Machtiging BOX 12", "Machtiging BOX 12")]
    public void A_labelled_reference_is_taken_out_of_the_text_of_a_rule(string text, string words) =>
        Assert.Equal(words, BankWords.WithoutCodes(text, []));

    [Theory]
    [InlineData("Gym", null, "Gym")]
    [InlineData("Gym", "Gym", "Gym")]
    [InlineData("Gym", "", null)]
    public void A_name_counts_for_the_account_only_when_every_company_on_it_has_that_name(
        string first, string? second, string? expected)
    {
        List<BankTransaction> payments = [DirectDebit("Collector", "a")];
        var given = new Dictionary<string, string> { [BankWords.PartyKey(payments[0])!] = first };
        if (second is not null)
        {
            payments.Add(payments[0] with { CreditorId = "NL00ZZZ000000000009" });
            if (second.Length > 0)
                given[BankWords.PartyKey(payments[1])!] = second;
        }

        var naming = new Naming(BankWords.WithAccountNames(given, payments), []);

        Assert.Equal(expected, naming.GivenToAccount(payments[0].CounterAccount));
    }

    private static BankTransaction DirectDebit(string name, string text) => new(
        "NL00TEST0123456789", "T1", new DateOnly(2026, 12, 1), -20m, "NL00TEST0000000002", name, "Incasso", text,
        "MND-TEST-001", Creditor);
}
