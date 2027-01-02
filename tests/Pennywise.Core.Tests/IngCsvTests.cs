using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class IngCsvTests
{
    private const string Own = "NL00TEST0000000011";
    private const string Shop = "NL00TEST0000000012";

    private const string English =
        "\"Date\";\"Name / Description\";\"Account\";\"Counterparty\";\"Code\";\"Debit/credit\";\"Amount (EUR)\";" +
        "\"Transaction type\";\"Notifications\";\"Resulting balance\";\"Tag\"";

    private const string Dutch =
        "\"Datum\";\"Naam / Omschrijving\";\"Rekening\";\"Tegenrekening\";\"Code\";\"Af Bij\";\"Bedrag (EUR)\";" +
        "\"Mutatiesoort\";\"Mededelingen\";\"Saldo na mutatie\";\"Tag\"";

    private static string Row(string date, string name, string amount, string balance, string said = "", string counter = Shop,
        string side = "Debit", string code = "GT") =>
        string.Join(';', new[] { date, name, Own, counter, code, side, amount, "Online Banking", said, balance, "" }
            .Select(field => $"\"{field}\""));

    private static BankStatement Read(params string[] lines) => BankFile.Read(new StringReader(string.Join("\r\n", lines)));

    private static BankTransaction Only(string said, string name = "Voorbeeld Energie", string counter = Shop, string code = "GT") =>
        Assert.Single(Read(English, Row("20261201", name, "10,00", "90,00", said, counter, code: code)).Transactions);

    [Fact]
    public void The_English_and_the_Dutch_header_give_the_same_payments()
    {
        var english = Read(English, Row("20261202", "To Oranje spaarrekening A00000000", "25,00", "65,00", "Value date: 02/12/2026", ""),
            Row("20261201", "Voorbeeld Energie", "10,00", "90,00",
                "Name: Voorbeeld Energie Description: Termijn IBAN: NL00TEST0000000012 Reference: 123 Mandate ID: M1 Creditor ID: NL00ZZZ000000000000 Value date: 01/12/2026"),
            Row("20261201", "Bakkerij Voorbeeld ARNHEM", "5,00", "100,00",
                "Card sequence no.: 001 01/12/2026 12:00 Term: AB1234 Value date: 01/12/2026", "", code: "BA"));
        var dutch = Read(Dutch, Row("20261202", "Naar Oranje spaarrekening A00000000", "25,00", "65,00", "Valutadatum: 02-12-2026", "", "Af"),
            Row("20261201", "Voorbeeld Energie", "10,00", "90,00",
                "Naam: Voorbeeld Energie Omschrijving: Termijn IBAN: NL00TEST0000000012 Kenmerk: 123 Machtiging ID: M1 Incassant ID: NL00ZZZ000000000000 Valutadatum: 01-12-2026", side: "Af"),
            Row("20261201", "Bakkerij Voorbeeld ARNHEM", "5,00", "100,00",
                "Pasvolgnr: 001 01-12-2026 12:00 Term: AB1234 Valutadatum: 01-12-2026", "", "Af", "BA"));

        Assert.Empty(english.Errors);
        Assert.Empty(dutch.Errors);
        Assert.Equal(english.Transactions.Select(row => row with { CounterName = "" }),
            dutch.Transactions.Select(row => row with { CounterName = "" }));
        Assert.Equal(english.Balances, dutch.Balances);
        Assert.Equal("", english.Transactions[0].Description);
        Assert.Equal(-10m, english.Transactions[1].Amount);
        Assert.Equal(new DateOnly(2026, 12, 1), english.Transactions[1].Date);
        Assert.Equal(
            [new StatementBalance(Own, new DateOnly(2026, 12, 1), 90m), new StatementBalance(Own, new DateOnly(2026, 12, 2), 65m)],
            english.Balances);
    }

    [Fact]
    public void A_comma_file_without_the_last_two_columns_is_read_without_a_balance()
    {
        var read = Read(
            "\"Date\",\"Name / Description\",\"Account\",\"Counterparty\",\"Code\",\"Debit/credit\",\"Amount (EUR)\",\"Transaction type\",\"Notifications\"",
            $"\"20261201\",\"Voorbeeld\",\"{Own}\",\"{Shop}\",\"GT\",\"Credit\",\"1234,56\",\"Transfer\",\"\"");

        Assert.Empty(read.Errors);
        Assert.Equal(1234.56m, Assert.Single(read.Transactions).Amount);
        Assert.Empty(read.Balances);
    }

    [Fact]
    public void Two_payments_that_look_the_same_each_have_a_key_of_their_own()
    {
        var read = Read(English, Row("20261201", "Bakker", "4,50", "91,00"), Row("20261201", "Bakker", "4,50", "95,50"));

        Assert.Equal(2, read.Transactions.Select(row => row.Reference).Distinct().Count());
    }

    [Fact]
    public void A_row_that_does_not_follow_from_the_one_before_is_refused_with_its_line()
    {
        var read = Read(English, Row("20261202", "Bakker", "4,50", "80,00"), Row("20261201", "Bakker", "4,50", "95,50"));

        Assert.Empty(read.Transactions);
        var error = Assert.Single(read.Errors);
        Assert.Equal(2, error.Row);
        Assert.Equal("Line 2: “Resulting balance” does not follow from the row before it in time.", error.Message);
    }

    [Theory]
    [InlineData("To Oranje spaarrekening A00000000 holiday", "")]
    [InlineData("", "To Oranje spaarrekening A00000000 holiday")]
    public void A_move_to_savings_gets_the_savings_account_as_counter_account(string name, string said)
    {
        var payment = Only(said, name.Length > 0 ? name : "Oranje spaarrekening", counter: "");

        Assert.Equal("A00000000", payment.CounterAccount);
        Assert.Equal("Oranje spaarrekening", payment.CounterName);
        Assert.Equal("holiday", payment.Description);
    }

    [Theory]
    [InlineData("Description: Invoice: 12 of March", "Invoice: 12 of March")]
    [InlineData("Description: Term: of the loan IBAN: NL00TEST0000000012", "Term: of the loan")]
    [InlineData("Description: Reference: see the letter Value date: 01/12/2026", "Reference: see the letter")]
    [InlineData("Omschrijving: Huur december Kenmerk: 2026-12", "Huur december")]
    public void A_description_with_a_colon_stays_whole(string said, string expected) =>
        Assert.Equal(expected, Only(said).Description);

    [Theory]
    [InlineData("Kenmerk: 12345 huur")]
    [InlineData("Naam: Jansen")]
    [InlineData("Term: 3")]
    [InlineData("Transactie: 123")]
    [InlineData("Valutadatum: 01-11-2026 huur")]
    public void A_label_inside_the_description_does_not_cut_it(string inner)
    {
        var payment = Only($"Omschrijving: {inner} IBAN: {Shop} Kenmerk: 99 Valutadatum: 01-12-2026", counter: "");

        Assert.Equal((inner, Shop), (payment.Description, payment.CounterAccount));
    }

    [Theory]
    [InlineData("Description: Term: 3 Reference: 99 Value date: 01/12/2026", "Term: 3")]
    [InlineData("Description: Reference: 12 rent Reference: 99 Mandate ID: M-001", "Reference: 12 rent")]
    [InlineData("Description: Term: 3 Value date: 01/12/2026", "Term: 3")]
    public void A_description_without_an_IBAN_ends_at_the_label_that_follows_it(string said, string expected) =>
        Assert.Equal(expected, Only(said).Description);

    [Theory]
    [InlineData("NL00INGBTEST000000", true)]
    [InlineData("NL00TEST0000000011", false)]
    [InlineData("A00000000", false)]
    public void A_payment_account_of_ING_is_read(string number, bool read) => Assert.Equal(read, IngCsv.Reads(number));

    [Theory]
    [InlineData("NL00INGBTEST000000", true)]
    [InlineData("a00000000", false)]
    [InlineData("1000001", true)]
    public void A_savings_account_of_ING_has_no_file_to_read(string number, bool read) =>
        Assert.Equal(read, BankFile.Reads(number));

    [Fact]
    public void A_direct_debit_carries_the_mandate_and_the_creditor()
    {
        var payment = Only("Description: Termijn Mandate ID: M-001 Creditor ID: NL00ZZZ000000000000");

        Assert.Equal(("M-001", "NL00ZZZ000000000000"), (payment.Mandate, payment.CreditorId));
    }

    [Theory]
    [InlineData("Creditor ID: NL00ZZZ000000000000 Recurrent SEPA direct debit Value date: 01/12/2026")]
    [InlineData("Incassant ID: NL00ZZZ000000000000 Doorlopende incasso Valutadatum: 01-12-2026")]
    public void Text_after_an_ID_is_not_a_part_of_the_ID(string after)
    {
        var payment = Only($"Description: Termijn IBAN: {Shop} Algemeen Mandate ID: M-001 Doorlopend {after}", counter: "");

        Assert.Equal((Shop, "M-001", "NL00ZZZ000000000000"), (payment.CounterAccount, payment.Mandate, payment.CreditorId));
        Assert.Equal(Only($"Description: Termijn IBAN: {Shop} Mandate ID: M-001 Creditor ID: NL00ZZZ000000000000", counter: "").Reference,
            payment.Reference);
    }

    [Fact]
    public void The_column_names_are_read_in_any_case()
    {
        var read = Read(Dutch.Replace("Mutatiesoort", "MutatieSoort").Replace("Af Bij", "AF BIJ"),
            Row("20261201", "Bakker", "4,50", "91,00", side: "Af"));

        Assert.Empty(read.Errors);
        Assert.Equal(-4.5m, Assert.Single(read.Transactions).Amount);
    }

    [Theory]
    [InlineData("Card sequence no.:")]
    [InlineData("Card no:")]
    public void Each_card_label_is_a_label_and_not_the_description(string label)
    {
        var payment = Only($"{label} 001 01/12/2026 12:00 Transaction: AB12C3 Term: XY1234 Value date: 01/12/2026",
            "Bakkerij Voorbeeld", "", "BA");

        Assert.Equal("", payment.Description);
    }

    [Fact]
    public void A_move_to_savings_has_the_same_key_with_either_name_of_the_account() =>
        Assert.Equal(Only("", "To Oranje spaarrekening A00000000", "").Reference,
            Only("", "To Oranje savings account A00000000", "").Reference);

    [Theory]
    [InlineData(0, "01-12-2026", "“Date” is '01-12-2026', not a date as yyyymmdd.")]
    [InlineData(2, "", "“Account” is empty.")]
    [InlineData(5, "Out", "“Debit/credit” is 'Out', not “Debit”, “Credit”, “Af” or “Bij”.")]
    [InlineData(6, "4.50", "“Amount (EUR)” is '4.50', not an amount as 1234,56.")]
    [InlineData(9, "much", "“Resulting balance” is 'much', not an amount as 1234,56.")]
    [InlineData(10, "a\";\"b", "12 fields instead of 11.")]
    public void A_row_that_cannot_be_read_is_refused_with_its_line(int column, string value, string problem)
    {
        string[] fields = ["20261201", "Bakker", Own, Shop, "GT", "Debit", "4,50", "Online Banking", "", "95,50", ""];
        fields[column] = value;

        var read = Read(English, string.Join(';', fields.Select(field => $"\"{field}\"")));

        Assert.Empty(read.Transactions);
        Assert.Equal($"Line 2: {problem}", Assert.Single(read.Errors).Message);
    }

    [Fact]
    public void A_bad_row_of_a_file_without_a_balance_saves_nothing()
    {
        var read = Read(English.Replace(";\"Resulting balance\";\"Tag\"", ""),
            $"\"20261201\";\"Bakker\";\"{Own}\";\"{Shop}\";\"GT\";\"Debit\";\"4.50\";\"Online Banking\";\"\"");

        Assert.Empty(read.Transactions);
        Assert.Equal(2, Assert.Single(read.Errors).Row);
    }

    [Theory]
    [InlineData("Cafe Voorbeeld OOSTENDE BEL", " BEL")]
    [InlineData("Supermarkt Voorbeeld UTRECHT NLD", "")]
    public void A_card_payment_abroad_keeps_the_country_in_how_it_was_paid(string name, string added) =>
        Assert.Equal($"{Only("Card no: 001", "Supermarkt", "", "BA").Method}{added}", Only("Card no: 001", name, "", "BA").Method);

    [Theory]
    [InlineData("Supermarkt Voorbeeld 12 UTRECHT NLD", "Supermarkt Voorbeeld 12")]
    [InlineData("Bakkerij Voorbeeld ARNHEM", "Bakkerij Voorbeeld")]
    [InlineData("Supermarkt Voorbeeld DEN HAAG NLD", "Supermarkt Voorbeeld")]
    [InlineData("Supermarkt Voorbeeld CAPELLE AAN DEN IJSSEL NLD", "Supermarkt Voorbeeld")]
    [InlineData("Tankstation ESSO UTRECHT", "Tankstation ESSO")]
    [InlineData("Tankstation SHELL UTRECHT", "Tankstation SHELL")]
    public void The_place_is_left_out_of_the_name_of_a_shop(string name, string expected) =>
        Assert.Equal(expected, Only("Card no: 001", name, "", "BA").CounterName);

    [Fact]
    public void A_file_of_an_unknown_bank_names_the_banks_that_are_read()
    {
        var read = Read("Boekdatum;Bedrag;Naam", "01-12-2026;1,00;Iemand");

        Assert.Equal("Pennywise does not know this file. It reads the export of Knab and of ING.",
            Assert.Single(read.Errors).Message);
    }

    [Fact]
    public void A_file_with_a_missing_column_names_it()
    {
        var read = Read(English.Replace("\"Notifications\";", ""));

        Assert.Equal("This is not a full export of ING. 1 column is missing.", Assert.Single(read.Errors).Message);
    }

    [Fact]
    public void A_key_that_is_stored_as_a_whole_is_known()
    {
        var second = new IngKey("same", 2, 2, 91m);

        Assert.True(second.KnownAmong([new IngKey("same", 1, 1, null), second]));
    }

    [Theory]
    [InlineData("", "91,00", true)]
    [InlineData("91,00", "", true)]
    [InlineData("91,00", "91,00", true)]
    [InlineData("95,50", "91,00", false)]
    public void A_stored_key_is_known_with_or_without_the_balance(string stored, string read, bool known)
    {
        IngKey Key(string balance) => new("same", 1, 1, balance.Length == 0 ? null : decimal.Parse(balance.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture) / 100);

        Assert.Equal(known, Key(read).KnownAmong([Key(stored)]));
    }
}
