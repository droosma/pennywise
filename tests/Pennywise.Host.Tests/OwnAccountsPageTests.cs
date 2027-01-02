using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class OwnAccountsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/eigen-rekeningen";
    private const string ImportPage = "/transacties/inlezen";
    private const string QuestionsPage = "/transacties/vragen";
    private const string Bills = "NL00TEST0123456789";
    private const string Iban = "NL00TEST0000000007";
    private const string Water = "NL00TEST0000000003";
    private const string Person = "NL00TEST0000000009";
    private const string Household = "S. Voorbeeld en N. Voorbeeld";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public OwnAccountsPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private static string[] Year =>
    [
        Row("T1", "1000001", Household, "Sparen"),
        Row("T2", "1000001", Household, "Sparen"),
        Row("T3", "1000002", Household, "Dieren Eten"),
        Row("T4", Iban, Household, "Overboeking"),
        Row("T5", Water, Household, "Termijn", "Incasso", "NL00ZZZ000000000001"),
    ];

    [Fact]
    public async Task The_import_result_and_the_questions_point_to_the_page_and_a_direct_debit_is_not_on_it()
    {
        var browser = await SignedIn();

        var imported = await Import(browser, Year);
        var questions = await Read(await browser.GetAsync(await QuestionAbout(browser, Iban)));
        var debit = await Read(await browser.GetAsync(await QuestionAbout(browser, Water)));
        var page = await Read(await browser.GetAsync(Page));

        Assert.Contains("3 accounts look like your own.", imported);
        Assert.Contains($"href=\"{Page}\"", imported);
        Assert.Contains($"href=\"{Page}\"", questions);
        Assert.DoesNotContain($"{Page}?number={Water}", debit);
        Assert.Contains($"{Page}?number={Iban}", questions);
        Assert.Contains("value=\"Dieren Eten\"", page);
        Assert.Contains("A personal account needs that person in the budget first.", page);
        Assert.Contains("2 payments: <span class=\"n\">€ 0,00</span> in, <span class=\"n\">€ 20,00</span> out", page);
        Assert.Contains("1 December 2026", page);
        Assert.DoesNotContain(Water, page);
        Assert.Matches("<form method=\"post\" class=\"sheet\"[^>]*>\\s*<input[^>]*>\\s*<p class=\"links\"><a href=\"/rekeningen\">Back to the accounts</a></p>", page);
    }

    private async Task<string> QuestionAbout(HttpClient browser, string counter)
    {
        var id = _host.Services.GetRequiredService<TransactionStore>().Unplaced()
            .First(row => row.Transaction.CounterAccount == counter).Id;
        var page = await Read(await browser.GetAsync($"{QuestionsPage}?vraag={id}"));
        Assert.Contains($"name=\"ids\" value=\"{id}", page);
        return $"{QuestionsPage}?vraag={id}";
    }

    [Fact]
    public async Task One_save_places_all_payments_of_the_ticked_accounts_as_transfers()
    {
        var browser = await SignedIn();
        await Import(browser, Year);

        var saved = await Save(browser, Page, Account("1000001", "Sparen"), Account("1000002", "Dieren"),
            Account(Iban, "Sparen"));

        Assert.Contains("Saved: 3 own accounts. 4 payments placed as transfer.", saved);
        Assert.Equal(["T5"], Store.Unplaced().Select(row => row.Transaction.Reference));
        Assert.Contains("To do</span> <span class=\"count\">1</span></a>", saved);
        Assert.Contains("No account is waiting to be confirmed.", saved);
    }

    [Fact]
    public async Task An_account_that_is_not_ticked_stays_a_question_and_is_not_offered_again()
    {
        var browser = await SignedIn();
        await Import(browser, Year);

        var saved = await Save(browser, Page, Account("1000001", "Sparen"), Account("1000002", "Dieren", own: false),
            Account(Iban, "Sparen"));
        var again = await Import(browser, Row("T6", "1000001", Household, "Sparen"), Row("T7", "1000002", Household, "Eten"));

        Assert.Contains("<summary>Not ticked: 1 account</summary>", saved);
        Assert.Contains("<bdi>Dieren</bdi> <small>1 payment</small></span><span class=\"n\">€ 10,00</span>", saved);
        Assert.Contains("href=\"/transacties/rekeningen\">Find them under Own accounts</a>", saved);
        Assert.Equal(["T3", "T5", "T7"], Store.Unplaced().Select(row => row.Transaction.Reference).Order());
        Assert.DoesNotContain("like your own", again);
        Assert.Contains("No account is waiting to be confirmed.", await Read(await browser.GetAsync(Page)));
    }

    [Fact]
    public async Task An_empty_name_is_refused_at_the_row_and_two_rows_may_have_the_same_name()
    {
        var browser = await SignedIn();
        await Import(browser, Year);

        var refused = await Save(browser, Page, Account("1000001", "Sparen"), Account("1000002", " "), Account(Iban, "Sparen"));

        Assert.Contains("Nothing is saved.", refused);
        Assert.Contains("Enter a name for this account.", refused);
        Assert.Single(Store.Accounts());
        Assert.Equal(5, Store.Unplaced().Count);

        await Save(browser, Page, Account("1000001", "Sparen"), Account("1000002", "Sparen"), Account(Iban, "Sparen"));

        Assert.Equal(4, Store.Accounts().Count);
    }

    [Fact]
    public async Task Two_bills_accounts_are_refused_and_no_account_is_saved()
    {
        var browser = await SignedIn();
        await Import(browser, Year);
        Store.ChangeAccount(Store.Accounts().Single().Id, "Lasten", AccountKind.Joint, "joint");

        var page = await Read(await TemporaryHost.Submit(browser, ImportPage, Page,
            ("rows[0].Number", "1000001"), ("rows[0].Name", "Sparen"), ("rows[0].Kind", "Bills"),
            ("rows[0].Owner", "joint"), ("rows[0].Own", "true"),
            ("rows[1].Number", "1000002"), ("rows[1].Name", "Dieren"), ("rows[1].Kind", "Bills"),
            ("rows[1].Owner", "joint"), ("rows[1].Own", "true")));

        Assert.Contains("Only one account can have the kind Savings for bills.", page);
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task A_new_bills_account_takes_over_and_the_message_says_so()
    {
        var browser = await SignedIn();
        await Import(browser, Year);

        var response = await TemporaryHost.Submit(browser, ImportPage, Page,
            ("rows[0].Number", "1000001"), ("rows[0].Name", "Sparen"), ("rows[0].Kind", "Bills"),
            ("rows[0].Owner", "joint"), ("rows[0].Own", "true"));
        var saved = await Read(await browser.GetAsync(response.Headers.Location));

        Assert.Contains("Sparen is now used for this, not Lasten.", saved);
        var stored = Store.Accounts().Single(account => account.Number == "1000001").Id;
        Assert.Equal(stored, _host.Services.GetRequiredService<BalanceStore>().BillsAccount);
    }

    [Fact]
    public async Task A_payment_to_a_name_of_the_household_shows_its_words_in_the_list()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");
        Store.AddAccount("1000009", "Holiday", AccountKind.Pot, "joint");
        await Import(browser, Row("T1", "1000009", "Sam Voorbeeld", "Sparen"),
            Row("T2", Person, "Sam Voorbeeld", "Vakantie"));

        var page = await Read(await browser.GetAsync($"{Page}?number={Person}"));

        Assert.Contains("-€ 10,00</a> Vakantie<details class=\"behind bank\">", page);
    }

    [Fact]
    public async Task An_account_that_was_not_offered_is_not_added()
    {
        var browser = await SignedIn();
        await Import(browser, Year);

        var page = await Save(browser, Page, Account(Water, "Water"));

        Assert.Contains("This list changed in the meantime, so nothing is saved.", page);
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task An_account_of_one_person_is_confirmed_from_its_question()
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", Person, "Sam Voorbeeld", "Eigen"));
        var asked = $"{Page}?number={Person}";

        Assert.Contains("Also an own account", await Read(await browser.GetAsync(QuestionsPage)));
        Assert.Contains($"value=\"{Person}\"", await Read(await browser.GetAsync(asked)));

        var saved = await Save(browser, asked, Account(Person, "Eigen"));

        Assert.Contains("Saved: 1 own account. 1 payment placed as transfer.", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task An_expired_form_says_to_try_again()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("The page had expired", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    private static (string Number, string Name, bool Own) Account(string number, string name, bool own = true) =>
        (number, name, own);

    private static async Task<string> Save(
        HttpClient browser, string action, params (string Number, string Name, bool Own)[] rows)
    {
        var fields = rows.SelectMany((row, index) => new (string, string)[]
        {
            ($"rows[{index}].Number", row.Number), ($"rows[{index}].Name", row.Name), ($"rows[{index}].Kind", "Pot"),
            ($"rows[{index}].Owner", "joint"), ($"rows[{index}].Own", row.Own ? "true" : "false"),
        });
        var response = await TemporaryHost.Submit(browser, ImportPage, action, [.. fields]);
        return response.StatusCode == HttpStatusCode.Redirect
            ? await Read(await browser.GetAsync(response.Headers.Location))
            : await Read(response);
    }

    private async Task<string> Import(HttpClient browser, params string[] rows)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");

        return await Read(await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows])));
    }

    private static string Row(string reference, string counter, string holder, string description,
        string method = "Overboeking", string creditor = "") =>
        $"{Bills};01-12-2026;EUR;Afschrijvingen;10,00;{counter};{holder};{method};{description};;{creditor};{reference}";

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
