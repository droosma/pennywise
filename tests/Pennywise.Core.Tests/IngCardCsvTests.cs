using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class IngCardCsvTests
{
    private const string Card = "1234 **** **** 5678";

    private const string English =
        "\"Date\";\"Name / Description\";\"Transaction type\";\"Debit/credit\";\"Amount (EUR)\";\"Notifications\";\"Card number\"";

    private const string Dutch =
        "\"Datum\";\"Naam / Omschrijving\";\"Mutatiesoort\";\"Af Bij\";\"Bedrag (EUR)\";\"Mededelingen\";\"Kaartnummer\"";

    private static string Row(string date, string name, string amount, string side = "Debit", string card = Card, string said = "") =>
        string.Join(';', new[] { date, name, "Payment", side, amount, said, card }.Select(field => $"\"{field}\""));

    private static BankStatement Read(params string[] lines) => BankFile.Read(new StringReader(string.Join("\r\n", lines)));

    [Fact]
    public void A_purchase_a_refund_and_a_repayment_are_read_oldest_first_with_the_card_number()
    {
        var read = Read(English,
            Row("2026-12-03", "AFLOSSING", "64.95", "Credit", ""),
            Row("2026-12-02", "Voorbeeld Sport", "10.00", "Credit"),
            Row("2026-12-01", "Voorbeeld Sport", "64.95", said: "USD 70.00"));

        Assert.Empty(read.Errors);
        Assert.Equal("ING", read.Bank);
        Assert.Equal(["1234********5678"], read.CardNumbers!);
        Assert.Equal([-64.95m, 10m, 64.95m], read.Transactions.Select(row => row.Amount));
        Assert.Equal([CardRow.Purchase, CardRow.Refund, CardRow.Repayment], read.Transactions.Select(row => IngCardCsv.Kind(row)!.Value));
        Assert.Equal("USD 70.00", read.Transactions[0].Description);
    }

    [Fact]
    public void The_Dutch_column_names_give_the_same_payments()
    {
        var english = Read(English, Row("2026-12-01", "Voorbeeld", "5.00"));
        var dutch = Read(Dutch, Row("2026-12-01", "Voorbeeld", "5.00", "Af"));

        Assert.Equal(english.Transactions, dutch.Transactions);
    }

    [Theory]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("12.50", 12.50)]
    [InlineData("12", 12)]
    public void An_amount_has_a_point_before_the_cents(string typed, double amount)
    {
        var read = Read(English, Row("2026-12-01", "Voorbeeld", typed));

        Assert.Equal(-(decimal)amount, Assert.Single(read.Transactions).Amount);
    }

    [Theory]
    [InlineData("1.234,56")]
    [InlineData("12,50")]
    [InlineData("-1.00")]
    public void An_amount_of_the_other_notation_saves_nothing_and_names_the_line(string typed)
    {
        var read = Read(English, Row("2026-12-02", "Voorbeeld", "12.50"), Row("2026-12-01", "Voorbeeld", typed));

        Assert.Empty(read.Transactions);
        Assert.Equal("ING", read.Bank);
        Assert.Equal(3, Assert.Single(read.Errors).Row);
    }

    [Fact]
    public void Equal_rows_of_one_day_have_their_own_keys_and_a_second_file_gives_the_same_ones()
    {
        var two = Read(English, Row("2026-12-01", "Voorbeeld", "9.99"), Row("2026-12-01", "Voorbeeld", "9.99"));
        var one = Read(English, Row("2026-12-02", "Other", "1.00"), Row("2026-12-01", "Voorbeeld", "9.99"));

        Assert.Equal(2, two.Transactions.Select(row => row.Reference).Distinct().Count());
        Assert.Contains(one.Transactions[0].Reference, two.Transactions.Select(row => row.Reference));
    }

    [Theory]
    [InlineData("card 000000000000 2026.csv", "000000000000")]
    [InlineData("card-0000000000001.csv", null)]
    [InlineData("card.csv", null)]
    public void Twelve_digits_in_the_name_of_the_file_are_offered_as_the_number(string name, string? number) =>
        Assert.Equal(number, IngCardCsv.NumberInName(name));
}
