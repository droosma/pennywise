using System.Text;
using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class KnabCsvTests
{
    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private static string Row(
        string account = "NL00TEST0123456789", string date = "03-12-2026", string currency = "EUR",
        string direction = "Afschrijvingen", string amount = "10,00", string description = "Test", string reference = "T1") =>
        $"{account};{date};{currency};{direction};{amount};NL00TEST0000000001;Sam Voorbeeld;Overboeking;{description};;;{reference}";

    private static BankStatement Read(params string[] lines) => KnabCsv.Read(new StringReader(string.Join('\n', lines) + "\n"));

    private static string Sample => Path.Combine(AppContext.BaseDirectory, "samples", "knab.csv");

    [Fact]
    public void The_sample_gives_its_transactions_and_total()
    {
        using var reader = File.OpenText(Sample);

        var result = KnabCsv.Read(reader);

        Assert.Empty(result.Errors);
        Assert.False(result.MayBeCutOff);
        Assert.Equal(["T0000001", "T0000002", "T0000003", "T0000004", "T0000005"], result.Transactions.Select(t => t.Reference));
        Assert.Equal([1850.00m, -1234.56m, -48.75m, 10m, -250.00m], result.Transactions.Select(t => t.Amount));
        Assert.Equal(326.69m, result.Transactions.Sum(t => t.Amount));
        Assert.Equal(
            new BankTransaction("NL00TEST0123456789", "T0000002", new DateOnly(2026, 12, 2), -1234.56m,
                "NL00TEST0000000002", "Voorbeeld Hypotheken", "Incasso", "Hypotheek december; rente en aflossing",
                "MND-TEST-001", "NL00ZZZ000000000001"),
            result.Transactions[1]);
        Assert.Equal("Termijn december\nKlantnummer 000123", result.Transactions[2].Description);
        Assert.Equal("Terugbetaling \"cadeau\"", result.Transactions[3].Description);
        Assert.Null(result.Transactions[0].Mandate);
        Assert.Null(result.Transactions[0].CreditorId);
        Assert.Equal("1000001", result.Transactions[4].CounterAccount);
    }

    [Theory]
    [InlineData("Afschrijvingen", "1.234,56", "-1234.56")]
    [InlineData("Bijschrijvingen", "10", "10")]
    [InlineData("Bijschrijvingen", "1234,5", "1234.5")]
    [InlineData("Afschrijvingen", "1.000.000,00", "-1000000")]
    public void The_direction_gives_the_sign(string direction, string amount, string expected)
    {
        var result = Read(Header, Row(direction: direction, amount: amount));

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Assert.Single(result.Transactions).Amount);
    }

    [Fact]
    public void Columns_are_found_by_name()
    {
        var reversed = string.Join(';', Header.Split(';').Reverse()) + ";Boekdatum;";
        var row = string.Join(';', Row().Split(';').Reverse()) + ";03-12-2026;";

        var result = Read(reversed, row);

        Assert.Empty(result.Errors);
        Assert.Equal("T1", Assert.Single(result.Transactions).Reference);
    }

    [Fact]
    public void A_value_beyond_the_last_named_column_is_an_error()
    {
        const string shifted = "NL00TEST0123456789;03-12-2026;EUR;Afschrijvingen;10,00;NL00TEST0000000001;Sam Voorbeeld;Incasso;een;twee;MND;ZZZ;T1;";

        var result = Read(Header + ";", shifted);

        Assert.Empty(result.Transactions);
        Assert.Equal(new RowError(2, "Line 2: 14 fields instead of 12."), Assert.Single(result.Errors));
    }

    [Fact]
    public void The_title_line_above_the_columns_is_skipped()
    {
        var result = Read("KNAB EXPORT;;;", Header, Row(), Row(direction: "?"));

        Assert.Single(result.Transactions);
        Assert.Equal(4, Assert.Single(result.Errors).Row);
    }

    [Theory]
    [InlineData("\n", false)]
    [InlineData("\n", true)]
    [InlineData("\r\n", false)]
    [InlineData("\r\n", true)]
    public void Line_endings_and_a_byte_order_mark_make_no_difference(string newline, bool mark)
    {
        var text = (mark ? "\uFEFF" : "") + string.Join(newline, Header, Row(description: $"\"een{newline}twee\""), Row(reference: "T2")) + newline;

        var fromText = KnabCsv.Read(new StringReader(text));
        var fromBytes = KnabCsv.Read(new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(text))));

        foreach (var result in new[] { fromText, fromBytes })
        {
            Assert.Empty(result.Errors);
            Assert.Equal(["T1", "T2"], result.Transactions.Select(t => t.Reference));
            Assert.Equal("een\ntwee", result.Transactions[0].Description);
        }
    }

    [Fact]
    public void A_missing_column_is_named()
    {
        var result = Read(Header.Replace(";Referentie", ""), Row());

        Assert.Empty(result.Transactions);
        var error = Assert.Single(result.Errors);
        Assert.Equal((1, "This is not a full export of Knab. 1 column is missing."), (error.Row, error.Message));
        Assert.Equal(["Referentie"], error.Named);
    }

    [Fact]
    public void A_file_of_another_bank_is_refused()
    {
        var result = Read("\"Datum\",\"Naam / Omschrijving\",\"Rekening\"", "\"20261203\",\"Test\",\"NL00TEST0123456789\"");

        Assert.Empty(result.Transactions);
        var error = Assert.Single(result.Errors);
        Assert.StartsWith("This is not a full export of Knab. ", error.Message);
        Assert.Equal("Rekeningnummer", error.Named![0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    [InlineData("\r\n\r\n")]
    public void An_empty_file_is_refused(string text)
    {
        var result = KnabCsv.Read(new StringReader(text));

        Assert.Empty(result.Transactions);
        Assert.Equal("The file is empty.", Assert.Single(result.Errors).Message);
    }

    public static TheoryData<string, string> BrokenRows => new()
    {
        { Row(direction: "Onbekend"), "“CreditDebet” is 'Onbekend', not “Bijschrijvingen” or “Afschrijvingen”." },
        { Row(currency: "USD"), "“Valutacode” is 'USD', not EUR." },
        { Row(date: "2026-12-03"), "“Transactiedatum” is '2026-12-03', not a date as dd-mm-yyyy." },
        { Row(date: "31-02-2026"), "“Transactiedatum” is '31-02-2026', not a date as dd-mm-yyyy." },
        { Row(amount: "12.50"), "“Bedrag” is '12.50', not an amount as 1.234,56." },
        { Row(amount: "-10,00"), "“Bedrag” is '-10,00', not an amount as 1.234,56." },
        { Row(amount: "1,234"), "“Bedrag” is '1,234', not an amount as 1.234,56." },
        { Row(amount: ""), "“Bedrag” is '', not an amount as 1.234,56." },
        { Row(amount: new string('9', 40)), $"“Bedrag” is '{new string('9', 40)}', not an amount as 1.234,56." },
        { Row(account: ""), "“Rekeningnummer” is empty." },
        { Row(reference: ""), "“Referentie” is empty." },
        { "NL00TEST0123456789;03-12-2026", "2 fields instead of 12." },
        { Row(description: "een;twee"), "13 fields instead of 12." },
        { ";;;", "4 fields instead of 12." },
        { Row(description: "\"een\" twee"), "There is text after a closing quotation mark." },
        { Row(description: "\"niet dicht"), "A quotation mark is not closed." },
    };

    [Theory]
    [MemberData(nameof(BrokenRows))]
    public void A_broken_row_is_an_error_with_its_row_number(string row, string problem)
    {
        var result = Read(Header, Row(), row);

        Assert.Single(result.Transactions);
        Assert.Equal(new RowError(3, $"Line 3: {problem}"), Assert.Single(result.Errors));
    }

    [Fact]
    public void Each_row_is_a_transaction_or_an_error_and_keeps_its_line_number()
    {
        var result = Read(Header, Row(description: "\"een\ntwee\""), "", Row(currency: "USD"), Row(reference: "T2"), "\"\"");

        Assert.Equal(2, result.Transactions.Count);
        Assert.Equal([5, 7], result.Errors.Select(e => e.Row));
    }

    [Theory]
    [InlineData("later", "A quotation mark is not closed.")]
    [InlineData("\"later\"", "There is text after a closing quotation mark.")]
    public void A_broken_quote_does_not_swallow_the_rows_after_it(string later, string problem)
    {
        var result = Read(Header, Row(description: "\"niet dicht"), Row(reference: "T2"), Row(description: later, reference: "T3"));

        Assert.Equal(["T2", "T3"], result.Transactions.Select(t => t.Reference));
        Assert.Equal(new RowError(2, $"Line 2: {problem}"), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData(1999, false)]
    [InlineData(2000, true)]
    [InlineData(2001, true)]
    public void A_file_at_the_export_limit_may_be_cut_off(int rows, bool expected)
    {
        var lines = Enumerable.Range(1, rows - 1).Select(i => Row(reference: $"T{i}")).Append(Row(currency: "USD"));

        Assert.Equal(expected, Read([Header, .. lines]).MayBeCutOff);
    }
}
