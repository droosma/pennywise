namespace Pennywise.Core.Tests;

public sealed class PartyNamesTests
{
    private const string Company = "NL00TEST0000000002";
    private const string Creditor = "NL00ZZZ000000000001";
    private const string Second = "NL00ZZZ000000000002";

    [Fact]
    public void The_key_is_the_creditor_id_or_else_the_account_number()
    {
        Assert.Equal(Creditor, PartyNames.Key(Payment(" nl00zzz000000000001 ")));
        Assert.Equal(Company, PartyNames.Key(Payment(null, "nl00 test 0000 0000 02")));
        Assert.Null(PartyNames.Key(Payment(null, "")));
    }

    [Fact]
    public void A_name_of_a_creditor_id_is_on_every_payment_with_it()
    {
        var names = Named([(Creditor, "Insurance")], Payment(Creditor));

        Assert.Equal(new GivenName("Insurance", false), names.Of(Payment(Creditor, "NL00TEST0000000009")));
    }

    [Fact]
    public void A_direct_debit_without_an_own_name_takes_the_name_of_its_account()
    {
        var names = Named([(Company, "Insurance")], Payment(null), Payment(Creditor));

        Assert.Equal(new GivenName("Insurance", true), names.Of(Payment(Creditor)));
    }

    [Fact]
    public void The_name_of_the_creditor_id_wins_from_the_name_of_the_account()
    {
        var names = Named([(Company, "Refunds"), (Creditor, "Insurance")], Payment(Creditor));

        Assert.Equal("Insurance", names.Of(Payment(Creditor))!.Name);
        Assert.Equal("Refunds", names.Of(Payment(null))!.Name);
    }

    [Fact]
    public void A_payment_without_a_creditor_id_takes_the_name_of_the_only_creditor_id_of_its_account()
    {
        var names = Named([(Creditor, "Insurance")], Payment(Creditor), Payment(Creditor), Payment(null));

        Assert.Equal(new GivenName("Insurance", true), names.Of(Payment(null)));
    }

    [Fact]
    public void An_account_with_two_creditor_ids_passes_no_name_on()
    {
        var names = Named([(Creditor, "Insurance")], Payment(Creditor), Payment(Second), Payment(null));

        Assert.Null(names.Of(Payment(Second)));
        Assert.Null(names.Of(Payment(null)));
    }

    [Fact]
    public void The_given_name_is_the_title_and_the_words_of_the_bank_stay_below()
    {
        var naming = new Naming([]) { Parties = Named([(Creditor, "Insurance")]) };

        var readable = naming.Of(Payment(Creditor) with { Description = "Premie december Vvd. 01-12-2026" });

        Assert.Equal("Insurance", readable.Title);
        Assert.Equal("Premie december, due 1 December", readable.Line);
        Assert.Equal("Premie december Vvd. 01-12-2026", readable.Original);
    }

    [Fact]
    public void The_search_and_the_question_to_the_model_use_the_given_name()
    {
        var naming = new Naming([]) { Parties = Named([(Creditor, "Insurance package")]) };
        var payment = new Payment(1, 1, Payment(Creditor), []);

        var found = PaymentList.Of([payment], new PaymentFilter(Search: "package"), naming);
        var asked = Assert.Single(Questions.Group([new OpenPayment(1, 1, payment.Transaction)])).ForModel(naming);

        Assert.Single(found.Rows);
        Assert.Equal("Insurance package", asked.Holder);
    }

    private static PartyNames Named((string Key, string Name)[] names, params BankTransaction[] payments) =>
        new(names.ToDictionary(named => named.Key, named => named.Name), payments);

    private static BankTransaction Payment(string? creditor, string account = Company) => new(
        "NL00TEST0123456789", "R1", new DateOnly(2026, 12, 1), -20m, account, "Voorbeeld Verzekeringen", "Incasso",
        "Premie", null, creditor);
}
