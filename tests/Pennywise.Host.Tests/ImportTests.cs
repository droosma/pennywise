using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class ImportTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/inlezen";
    private const string AccountsPage = "/transacties/rekeningen";
    private const string Bills = "NL00TEST0123456789";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public ImportTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private static string Sample => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "knab.csv"));

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task The_counts_of_the_sample_file_add_up_to_its_rows()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        AddAccount("1000001", "Sparen");
        AddRules();

        var page = await Read(await TemporaryHost.Upload(browser, Page, Sample));

        Assert.Contains("Period: 1 December 2026 up to and including 20 December 2026.", page);
        Assert.Contains("Rows in the file: <strong>5</strong>", page);
        AssertCounts(page, added: 5, onLines: 1, transfers: 1, outside: 1, questions: 2, known: 0, errors: 0);
        Assert.Contains("Voorbeeld Hypotheken 2 December 2026 Wonen · Hypotheek -€ 1.234,56", Text(page));
        Assert.Contains("Transfer, own account Sparen", page);
        Assert.Contains("Outside the budget: cadeau", page);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task New_known_and_asked_rows_add_up_and_a_changed_row_is_an_error()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00"), Row("T2", "02-12-2026", "20,00")));

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(
            Row("T1", "01-12-2026", "10,00"), Row("T2", "02-12-2026", "25,00"), Row("T3", "03-12-2026", "30,00"))));

        Assert.Contains("Rows in the file: <strong>3</strong>", page);
        AssertCounts(page, added: 1, onLines: 0, transfers: 0, outside: 0, questions: 1, known: 1, errors: 1);
        Assert.Contains("<dt>Reference</dt>\n<dd>T2</dd>", page);
        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_payment_that_a_rule_places_as_a_deposit_is_counted_and_named_on_every_page()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Joint", AccountKind.Joint, "joint");
        _host.Services.GetRequiredService<RuleStore>().Add(new Rule(0, "NL00TEST0000000003", null, null, null, true,
            new RuleTarget.Deposit("Kim"), new AmountRange(1080m, 1320m)), User);

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(
            Row("T1", "20-12-2026", "1200,00").Replace("Afschrijvingen", "Bijschrijvingen"),
            Row("T2", "21-12-2026", "80,00").Replace("Afschrijvingen", "Bijschrijvingen"))));

        Assert.Contains("<summary>Deposits: 1</summary>", page);
        Assert.Contains("<summary>Questions: 1</summary>", page);
        Assert.Contains("Deposit of Kim for January 2027", page);
        Assert.Contains("Deposit of Kim for January 2027", await Read(await browser.GetAsync("/transacties")));
        var rules = Text(await Read(await browser.GetAsync("/transacties/regels")));
        Assert.Contains("from € 1.080,00 up to and including € 1.320,00", rules.Replace('\u00a0', ' '));
        Assert.Contains("is a deposit of Kim.", rules);
    }

    [Fact]
    public async Task A_bill_that_is_higher_than_its_parts_is_shown_as_unknown_and_counts_as_a_question()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        var line = _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("joint", "Wonen", "Verzekering", null, LineKind.Bill, new AmountVersion(117m, Rhythm.EveryMonths(1), null)),
            User);
        await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "117,00")));
        Store.SayWhatIsInIt(Store.Unplaced().Single().Id, [new BillPart(line, 117m)], new DateOnly(2026, 1, 1), User);

        await TemporaryHost.Upload(browser, Page, Csv(Row("T2", "02-12-2026", "119,10")));

        var list = await Read(await browser.GetAsync("/transacties"));
        Assert.Contains("Unknown, not divided yet", list);
        Assert.DoesNotContain("Outside the budget:", list);
        Assert.Contains("Questions (1)", list);
        Assert.Contains("is divided by what is in the bill.", Text(await Read(await browser.GetAsync("/transacties/regels"))));
    }

    [Fact]
    public async Task A_payment_that_is_placed_already_keeps_its_parts_after_a_later_import()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        var budget = _host.Services.GetRequiredService<BudgetStore>();
        long Add(string name, DateOnly? from) => budget.AddLine(
            new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Yearly, from)), User);
        var water = Add("Water", null);
        var tax = Add("Tax", new DateOnly(2027, 1, 1));
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, "NL00TEST0000000003", null, null, null, false, new RuleTarget.Lines([water, tax])), User);
        await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00")));
        var before = Assert.Single(Store.Payments()).Parts.Select(part => (part.LineId, part.Amount)).ToList();

        budget.ChangeAmount(water, new AmountVersion(900m, Rhythm.Yearly, new DateOnly(2026, 1, 1)), null, User);
        await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00"), Row("T2", "02-12-2026", "10,00")));

        var payments = Store.Payments().OrderBy(payment => payment.Transaction.Date).ToList();
        Assert.Equal([(water, -5m), (tax, -5m)], before.Select(part => (part.LineId!.Value, part.Amount)));
        Assert.Equal(before, payments[0].Parts.Select(part => (part.LineId, part.Amount)));
        Assert.Equal([(water, -9m), (tax, -1m)], payments[1].Parts.Select(part => (part.LineId!.Value, part.Amount)));
    }

    [Fact]
    public async Task The_same_file_again_adds_nothing_and_says_so()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        await TemporaryHost.Upload(browser, Page, Sample);

        var page = await Read(await TemporaryHost.Upload(browser, Page, Sample));

        Assert.Contains("There is nothing new in this file.", page);
        AssertCounts(page, added: 0, onLines: 0, transfers: 0, outside: 0, questions: 0, known: 5, errors: 0);
    }

    [Fact]
    public async Task A_file_with_one_broken_row_stores_nothing_and_names_the_row()
    {
        var browser = await SignedIn();

        var page = await Read(await TemporaryHost.Upload(browser, Page,
            Csv(Row("T1", "01-12-2026", "10,00"), Row("T2", "31-02-2026", "20,00"))));

        Assert.Contains("Nothing is saved", page);
        Assert.Contains("Line 3: “Transactiedatum” is '31-02-2026', not a date", page);
        Assert.Empty(Store.Accounts());
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task An_unknown_account_is_asked_first_and_then_the_file_is_read()
    {
        var browser = await SignedIn();

        var asked = await Read(await TemporaryHost.Upload(browser, Page, Sample));

        Assert.Contains("Pennywise does not know yet. Nothing is saved yet.", asked);
        Assert.Contains($"Account {Bills}", asked);
        Assert.Contains("A personal account needs that person in the budget first.", asked);
        Assert.Empty(Store.Accounts());

        var refused = await Read(await TemporaryHost.Upload(browser, Page, Sample, Account("Lasten", "")));

        Assert.Contains($"Choose the kind of account {Bills}.", refused);
        Assert.Contains("value=\"Lasten\"", refused);
        Assert.Empty(Store.Accounts());

        var read = await Read(await TemporaryHost.Upload(browser, Page, Sample, Account("Lasten", "Bills")));

        Assert.Contains("Rows in the file: <strong>5</strong>", read);
        Assert.Equal(("Lasten", AccountKind.Bills, "joint"),
            Store.Accounts().Select(account => (account.Name, account.Kind, account.Owner)).Single());
    }

    [Fact]
    public async Task Two_new_bills_accounts_in_one_file_are_refused_and_no_account_is_saved()
    {
        var browser = await SignedIn();
        const string second = "NL00TEST0000000005";
        var file = Csv(Row("T1", "01-12-2026", "10,00"), Row("T2", "02-12-2026", "20,00").Replace(Bills + ";", second + ";"));

        var page = await Read(await TemporaryHost.Upload(browser, Page, file,
            [.. Account("Lasten", "Bills"), ("accounts[1].Number", second), ("accounts[1].Name", "Tweede"),
                ("accounts[1].Kind", "Bills"), ("accounts[1].Owner", "joint")]));

        Assert.Contains("Only one account can have the kind Savings for bills. Nothing is saved yet.", page);
        Assert.Empty(Store.Accounts());
    }

    [Fact]
    public async Task A_new_bills_account_in_a_file_takes_over_and_the_page_says_so()
    {
        var browser = await SignedIn();
        AddAccount("NL00TEST0000000005", "Oud");

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00")),
            Account("Lasten", "Bills")));

        Assert.Contains("Lasten is now used for this, not Oud.", page);
        var stored = Store.Accounts().Single(account => account.Number == Bills).Id;
        Assert.Equal(stored, _host.Services.GetRequiredService<BalanceStore>().BillsAccount);
    }

    [Theory]
    [InlineData("11-12-2026", true)]
    [InlineData("01-12-2026", false)]
    public async Task A_gap_after_the_last_import_is_warned_about_and_overlap_is_not(string date, bool warned)
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00")));

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(Row("T2", date, "20,00"))));

        Assert.Equal(warned, page.Contains("There is a gap between the files"));
        if (warned)
            Assert.Contains("between 1 December 2026 and 11 December 2026", page);
    }

    [Fact]
    public async Task A_file_of_2000_rows_warns_that_payments_may_be_missing()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");

        var page = await Read(await TemporaryHost.Upload(browser, Page,
            Csv([.. Enumerable.Range(1, 2000).Select(number => Row($"T{number}", "01-12-2026", "1,00"))])));

        Assert.Contains("Payments may be missing", page);
        Assert.Contains("Rows in the file: <strong>2000</strong>", page);
    }

    [Fact]
    public async Task A_name_with_HTML_is_shown_as_text()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");

        var response = await TemporaryHost.Upload(browser, Page,
            Csv(Row("T1", "01-12-2026", "10,00", "<script>alert(1)</script>")));
        var html = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }

    [Theory]
    [InlineData(null, "Choose a file first.")]
    [InlineData("", "The file is empty.")]
    [InlineData(Header, "This file has no payments.")]
    public async Task A_file_without_payments_says_why(string? file, string message)
    {
        var page = await Read(await TemporaryHost.Upload(await SignedIn(), Page, file));

        Assert.Contains(message, page);
    }

    [Fact]
    public async Task A_file_over_10_MB_is_refused()
    {
        var page = await Read(await TemporaryHost.Upload(await SignedIn(), Page, new string('x', 10 * 1024 * 1024 + 1)));

        Assert.Contains("This file is larger than 10 MB. Nothing is saved.", page);
    }

    [Theory]
    [InlineData(Page)]
    [InlineData(AccountsPage)]
    public async Task A_form_that_expired_says_to_try_again(string path)
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("The page had expired", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    [Fact]
    public async Task An_added_savings_account_is_listed_and_turns_its_payments_into_transfers()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        await TemporaryHost.Upload(browser, Page, Sample);
        Assert.Equal(5, Store.Unplaced().Count);

        var response = await Add(browser, "1000001", "Vakantie");
        var page = await Read(await browser.GetAsync(AccountsPage));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(
            "<bdi>Vakantie</bdi></span><span class=\"n\">0001</span><span>Savings account</span><span>Joint</span>", page);
        Assert.Equal(4, Store.Unplaced().Count);
    }

    [Theory]
    [InlineData("nl00 test 0123 4567 89", "Nog eens", "This account number is already known.")]
    [InlineData("1000-001", "Sparen", "only letters and digits")]
    [InlineData("1000001", " ", "Give account 1000001 a name.")]
    public async Task A_refused_account_says_why_and_is_not_added(string number, string name, string message)
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");

        var page = await Read(await Add(browser, number, name));

        Assert.Contains(message, page);
        Assert.Single(Store.Accounts());
    }

    private static Task<HttpResponseMessage> Add(HttpClient browser, string number, string name) =>
        TemporaryHost.Submit(browser, AccountsPage, AccountsPage,
            ("Number", number), ("Name", name), ("Kind", "Pot"), ("Owner", "joint"));

    private static (string, string)[] Account(string name, string kind) =>
    [
        ("accounts[0].Number", Bills), ("accounts[0].Name", name), ("accounts[0].Kind", kind), ("accounts[0].Owner", "joint"),
    ];

    private static string Csv(params string[] rows) => string.Join('\n', [Header, .. rows]);

    private static string Row(string reference, string date, string amount, string name = "Voorbeeld Water") =>
        $"{Bills};{date};EUR;Afschrijvingen;{amount};NL00TEST0000000003;{name};Incasso;Termijn;;;{reference}";

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static void AssertCounts(
        string page, int added, int onLines, int transfers, int outside, int questions, int known, int errors)
    {
        var counts = Summary().Matches(page).ToDictionary(match => match.Groups[1].Value, match => int.Parse(match.Groups[2].Value));

        Assert.Equal(
            new Dictionary<string, int>
            {
                ["New"] = added, ["On budget lines"] = onLines, ["Transfers"] = transfers, ["Outside the budget"] = outside,
                ["Questions"] = questions, ["Already known"] = known, ["Errors"] = errors,
            },
            counts);
        Assert.Equal(added, onLines + transfers + outside + questions);
    }

    private static string Text(string page) => Space().Replace(Tag().Replace(Cents().Replace(BankSays().Replace(page, ""), ""), " "), " ");

    [GeneratedRegex("<details class=\"behind bank\">.*?</details>", RegexOptions.Singleline)]
    private static partial Regex BankSays();

    [GeneratedRegex("</?small>(?=,)|(?<=,[0-9]{2})</small>")]
    private static partial Regex Cents();

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    private void AddAccount(string number, string name) => Store.AddAccount(number, name, AccountKind.Bills, "joint");

    private void AddRules()
    {
        var line = _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("joint", "Wonen", "Hypotheek", null, LineKind.Bill, new AmountVersion(1234.56m, Rhythm.EveryMonths(1), null)),
            User);
        var rules = _host.Services.GetRequiredService<RuleStore>();
        rules.Add(new Rule(0, "NL00TEST0000000002", null, null, null, false, new RuleTarget.Lines([line])), User);
        rules.Add(new Rule(0, "NL00TEST0000000004", null, null, null, true, new RuleTarget.Outside("cadeau")), User);
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex(@"<summary>([^<:]+): (\d+)</summary>")]
    private static partial Regex Summary();
}
