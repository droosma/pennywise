using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BorrowedPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Borrowed = "/transacties/geleend";
    private const string Bills = "NL00TEST0000000001";
    private const string Joint = "NL00TEST0123456789";
    private const string Pot = "NL00TEST0000000003";
    private const string Card = "NL00TEST0000000005";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new()
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.Zero)),
    };

    private int _references;

    public BorrowedPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private LoanStore Loans => _host.Services.GetRequiredService<LoanStore>();

    [Fact]
    public async Task A_borrowed_payment_is_followed_until_it_is_back_and_each_step_can_be_undone()
    {
        var browser = await SignedIn();
        var food = Line("Cat food");
        var pot = Account(Pot);
        Store.SetPurpose(pot, new AccountPurpose(pot, [food]), User);
        await Import(browser,
            Row(Bills, "01-05-2026", "Afschrijvingen", "80,00", "", "Pet shop", "Advance for the cat"));
        var cost = Id("Pet shop");

        var asked = await Read(await browser.GetAsync($"/transacties/anders/{cost}"));
        Assert.Contains("name=\"Borrowed\" value=\"true\" checked=\"checked\"> Borrowed from <bdi>Savings for bills", asked);
        var saved = await Answer(browser, cost, $"{food}", pot);

        Assert.Contains("Borrowed from Savings for bills, comes back from Cat account.", saved);
        var overview = await Read(await browser.GetAsync("/"));
        Assert.Contains("Open to repay", overview);
        Assert.Contains("Is this still coming back?", overview);
        Assert.Contains("Lent to Cat food", overview);
        Assert.Contains("€ 80,00 lent", await Read(await browser.GetAsync("/rekeningen")));
        Assert.Contains("Cat food", await Read(await browser.GetAsync("/transacties?toon=tegoed")));

        await Import(browser, Row(Bills, "01-07-2026", "Bijschrijvingen", "45,00", Pot, "Cat account", "Back"));
        var page = await Read(await browser.GetAsync(Borrowed));
        Assert.Contains("Did this come back?", page);
        var back = Id("Cat account");
        var linked = await Post(browser, "Back", ("transfer", $"{back}"));

        Assert.Contains("€ 45,00 came back on 1 July 2026, € 35,00 is open.", linked);
        var line = await Read(await browser.GetAsync($"/transacties?regel={food}"));
        Assert.Contains("Went back", line);
        var undone = await Undo(browser, linked);
        Assert.Contains("Undone.", undone);
        Assert.Contains("€ 80,00 is open.", undone);

        var loan = Assert.Single(Loans.Book().Loans).Id;
        var later = await Post(browser, "StillComing", ("loan", $"{loan}"));
        Assert.Contains("Pennywise asks again in three months.", later);
        Assert.DoesNotContain("Is this still coming back?", later);
        var stays = await Post(browser, "StaysCost", ("loan", $"{loan}"));
        Assert.Contains("€ 80,00 stays a cost.", stays);
        Assert.DoesNotContain("Lent to Cat food", await Read(await browser.GetAsync("/")));
        Assert.Contains("the rest is expected back again", await Post(browser, "Expect", ("loan", $"{loan}")));

        var apart = await Post(browser, "TakeApart", ("loan", $"{loan}"));
        Assert.Contains("this is no longer borrowed money", apart);
        Assert.Empty(Loans.Book().Loans);
        Assert.NotEmpty(Store.Payments().Single(payment => payment.Id == cost).Parts);
    }

    [Fact]
    public async Task A_cost_outside_the_budget_can_be_borrowed_and_the_account_can_come_later()
    {
        var browser = await SignedIn();
        var pot = Account(Pot);
        await Import(browser, Row(Bills, "01-11-2026", "Afschrijvingen", "610,00", "", "Office shop", "Desk"));
        var cost = Id("Office shop");

        var saved = await Follow(browser, await TemporaryHost.Submit(browser, $"/transacties/anders/{cost}",
            $"/transacties/anders/{cost}", ("seen", ""), ("Pick", "other:One-time purchase"), ("AskedLoan", "true"),
            ("Borrowed", "true"), ("ComesBack", "")));

        Assert.Contains("Borrowed from Savings for bills.", saved);
        var loan = Assert.Single(Loans.Book().Loans);
        Assert.Null(loan.ComesBackFrom);
        var changed = await Post(browser, "From", ("loan", $"{loan.Id}"), ("from", $"{pot}"));
        Assert.Contains("comes back from Cat account", changed);

        var put = await Read(await browser.GetAsync($"{Borrowed}?put={Account(Bills)}&amount=35,00"));
        Assert.Contains("<strong>€ 35,00</strong> from <strong><bdi>Cat account", put);
        Assert.Contains("Type an amount up to € 610,00", await Read(await browser.GetAsync($"{Borrowed}?put={Account(Bills)}&amount=700")));
    }

    [Fact]
    public async Task Undoing_the_answer_also_undoes_the_loan()
    {
        var browser = await SignedIn();
        var food = Line("Cat food");
        await Import(browser, Row(Bills, "01-05-2026", "Afschrijvingen", "80,00", "", "Pet shop", "Food"));
        var cost = Id("Pet shop");
        var saved = await Answer(browser, cost, $"{food}", null);
        Assert.Single(Loans.Book().Loans);

        var url = Regex.Match(saved, "action=\"(/transacties/anders/[0-9]+\\?handler=Undo[^\"]+)\"").Groups[1].Value;
        await Follow(browser, await TemporaryHost.Submit(browser, $"/transacties/anders/{cost}", url));

        Assert.Empty(Loans.Book().Loans);
    }

    [Fact]
    public async Task Answering_a_borrowed_payment_that_was_still_to_do_keeps_the_loan_also_after_undo()
    {
        var browser = await SignedIn();
        var food = Line("Cat food");
        await Import(browser, Row(Bills, "01-05-2026", "Afschrijvingen", "80,00", "", "Pet shop", "Food"));
        var cost = Id("Pet shop");
        Loans.Borrow(cost, Account(Bills), Account(Pot), User);

        var asked = await Read(await browser.GetAsync($"/transacties/anders/{cost}"));
        var saved = await Follow(browser, await TemporaryHost.Submit(browser, "/transacties/vragen", "/transacties/vragen",
            ("ids", $"{cost}"), ("Pick", $"{food}"), ("AskedLoan", "true"), ("Borrowed", "true"),
            ("ComesBack", $"{Account(Pot)}")));
        var key = Regex.Match(saved, "handler=Undo[^\"]*key=([0-9a-f]+)").Groups[1].Value;
        if (key.Length == 0)
            key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        await Follow(browser, await TemporaryHost.Submit(browser, "/transacties/inlezen", "/transacties/vragen?handler=Undo",
            ("key", key)));

        Assert.Contains("name=\"Borrowed\" value=\"true\" checked=\"checked\">", asked);
        Assert.Single(Loans.Book().Loans);
        Assert.Empty(Store.Payments().Single(payment => payment.Id == cost).Parts);
    }

    [Fact]
    public async Task One_question_at_a_time_can_borrow_too_and_its_undo_takes_the_loan_away()
    {
        var browser = await SignedIn();
        var food = Line("Cat food");
        await Import(browser, Row(Bills, "01-05-2026", "Afschrijvingen", "80,00", "", "Pet shop", "Advance"));

        var saved = await Follow(browser, await TemporaryHost.Submit(browser, "/transacties/vragen", "/transacties/vragen",
            ("ids", $"{Id("Pet shop")}"), ("Pick", $"{food}"), ("AskedLoan", "true"), ("Borrowed", "true"),
            ("ComesBack", $"{Account(Pot)}")));

        Assert.Contains("Borrowed from Savings for bills, comes back from Cat account.", saved);
        var key = Regex.Match(saved, "handler=Undo[^\"]*key=([0-9a-f]+)").Groups[1].Value;
        if (key.Length == 0)
            key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        await Follow(browser, await TemporaryHost.Submit(browser, "/transacties/inlezen", "/transacties/vragen?handler=Undo",
            ("key", key)));

        Assert.Empty(Loans.Book().Loans);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Costs_on_the_card_and_one_transfer_are_proposed_and_refused_or_borrowed(bool answered)
    {
        var browser = await SignedIn();
        Store.AddAccount(Card, "Card", AccountKind.CreditCard, "joint");
        await Import(browser,
            Row(Card, "03-11-2026", "Afschrijvingen", "480,00", "", "Desk shop", "Desk top"),
            Row(Card, "04-11-2026", "Afschrijvingen", "130,00", "", "Leg shop", "Desk legs"),
            Row(Bills, "09-11-2026", "Afschrijvingen", "610,00", Joint, "Household", "Desk"));
        foreach (var id in new[] { Id("Desk shop"), Id("Leg shop") }.Where(_ => answered))
            Store.Place(id, new Placement.Outside("One-time purchase"), new PlacedBy.Person(User));
        var transfer = Store.Payments().Single(payment => payment.Transaction.Amount == -610m).Id;

        var proposed = await Read(await browser.GetAsync(Borrowed));
        Assert.Contains("2 costs of the 14 days before are the amount together", proposed);
        var refused = await Post(browser, "NotLent", ("transfer", $"{transfer}"));
        Assert.Contains("It is not proposed again.", refused);
        Assert.DoesNotContain("Borrowed with a transfer?", refused);
        await Undo(browser, refused);

        var lent = await Post(browser, "Lent", ("transfer", $"{transfer}"), ("from", ""));

        Assert.Contains("€ 610,00 is borrowed from Savings for bills.", lent);
        Assert.Contains("€ 610,00 is open.", lent);
        Assert.Contains("Desk shop", lent);
        Assert.Contains("Leg shop", lent);
        Assert.Contains("2 payments", await Read(await browser.GetAsync("/transacties?toon=tegoed")));
        Assert.Contains("This changed in the meantime", await Post(browser, "Lent", ("transfer", $"{transfer}")));
    }

    [Fact]
    public async Task A_transfer_without_a_cost_is_borrowed_with_a_name_and_wrong_input_says_what()
    {
        var browser = await SignedIn();
        await Import(browser, Row(Bills, "09-11-2026", "Afschrijvingen", "99,00", Joint, "Household", "Transfer"));
        var transfer = Store.Payments().Single().Id;

        Assert.Contains("Choose the transfer that was borrowed. Nothing is saved.", await Post(browser, "Named"));
        Assert.Contains("Give a name of at most 60 characters",
            await Post(browser, "Named", ("transfer", $"{transfer}"), ("name", " ")));
        var saved = await Post(browser, "Named", ("transfer", $"{transfer}"), ("name", "Desk"));

        Assert.Contains("€ 99,00 is borrowed from Savings for bills for Desk.", saved);
        Assert.Contains("This changed in the meantime", await Post(browser, "Back", ("transfer", $"{transfer}")));
        await Undo(browser, saved);
        Assert.Empty(Loans.Book().Loans);
        Assert.Contains("can no longer be undone here", await Post(browser, "Undo", ("key", "gone")));
    }

    private async Task<string> Answer(HttpClient browser, long cost, string pick, long? from) =>
        await Follow(browser, await TemporaryHost.Submit(browser, $"/transacties/anders/{cost}",
            $"/transacties/anders/{cost}", ("seen", ""), ("Pick", pick), ("AskedLoan", "true"), ("Borrowed", "true"),
            ("ComesBack", $"{from}")));

    private async Task<string> Post(HttpClient browser, string handler, params (string, string)[] fields) =>
        await Follow(browser, await TemporaryHost.Submit(browser, "/transacties/inlezen", $"{Borrowed}?handler={handler}", fields));

    private async Task<string> Undo(HttpClient browser, string page)
    {
        var url = Regex.Match(page, "action=\"(/transacties/geleend\\?handler=Undo[^\"]+)\"").Groups[1].Value;
        return await Follow(browser, await TemporaryHost.Submit(browser, "/transacties/inlezen", url));
    }

    private long Id(string name) => Store.Payments().Last(payment => payment.Transaction.CounterName == name).Id;

    private long Account(string number) => Store.Accounts().Single(account => account.Number == number).Id;

    private long Line(string name) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Monthly, null), false), User);

    private string Row(string account, string date, string direction, string amount, string counter, string name, string text) =>
        $"{account};{date};EUR;{direction};{amount};{counter};{name};Online bankieren;{text};;;R{++_references}";

    private async Task Import(HttpClient browser, params string[] rows) =>
        await Follow(browser, await TemporaryHost.Upload(browser, "/transacties/inlezen", string.Join('\n', [Header, .. rows])));

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response) =>
        await Read(response.StatusCode == HttpStatusCode.Redirect
            ? await browser.GetAsync(response.Headers.Location)
            : response);

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Store.AddAccount(Joint, "Household", AccountKind.Joint, "joint");
        Store.AddAccount(Bills, "Savings for bills", AccountKind.Bills, "joint");
        Store.AddAccount(Pot, "Cat account", AccountKind.Pot, "joint");
        return browser;
    }
}
