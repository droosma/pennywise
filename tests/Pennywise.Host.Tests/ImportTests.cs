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
    private const string Second = "NL00TEST0000000005";
    private const string Third = "NL00TEST0000000006";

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

        Assert.Contains("1 December 2026 up to and including 20 December 2026 · 5 new", page);
        Assert.Contains("Rows in the file: <strong>5</strong>", page);
        AssertCounts(page, added: 5, onLines: 1, transfers: 1, outside: 1, questions: 2, known: 0, errors: 0);
        Assert.Contains("2 Voorbeeld Hypotheken Hypotheek Wonen − € 1.234,56", Regex.Replace(Text(page), @"\s+", " "));
        Assert.Contains("Transfer, own account Sparen", page);
        Assert.Contains("Outside the budget: cadeau", page);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task The_month_above_an_imported_transfer_counts_the_move()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        AddAccount("NL00TEST0000000003", "Sparen");

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "400,00"))));

        AssertCounts(page, added: 1, onLines: 0, transfers: 1, outside: 0, questions: 0, known: 0, errors: 0);
        Assert.Contains("<h2>December 2026<span class=\"n\">− € 400<small>,00</small>", page);
    }

    [Fact]
    public async Task A_file_without_some_columns_names_them_behind_one_click()
    {
        var browser = await SignedIn();

        var page = await Read(await TemporaryHost.Upload(browser, Page,
            Header.Replace(";Omschrijving", "").Replace(";Referentie", "")));

        Assert.Contains("2 columns are missing.", page);
        Assert.Contains("<summary>Which columns</summary>", page);
        Assert.Contains("<bdi>“Omschrijving”</bdi>", page);
        Assert.Contains("<bdi>“Referentie”</bdi>", page);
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
        Assert.DoesNotContain("File: <bdi>", page);
        Assert.Contains("<dt>Reference</dt>\n<dd>T2</dd>", page);
        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_file_with_only_known_and_changed_rows_is_not_saved_and_named()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00")));

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
            [("changed.csv", Csv(Row("T1", "01-12-2026", "15,00")))]));

        Assert.Equal(["Not saved"], Statuses(page));
        Assert.Contains("<h2>Nothing is saved</h2>", page);
        Assert.Contains("1 row is not saved.", page);
        Assert.Contains("File: <bdi>changed.csv</bdi>", page);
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
        Assert.Contains("To do</span> <span class=\"count\">1</span></a>", list);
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

        Assert.Equal(["Nothing new"], Statuses(page));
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

    private static void AssertNoLooseBrace(string page)
    {
        var form = Regex.Match(page, "<form id=\"import\".*?</form>", RegexOptions.Singleline);
        Assert.True(form.Success);
        Assert.DoesNotContain("}", Regex.Replace(form.Value, "<[^>]*>", ""));
    }

    [Fact]
    public async Task An_unknown_account_is_asked_first_and_then_the_file_is_read()
    {
        var browser = await SignedIn();

        var asked = await Read(await TemporaryHost.Upload(browser, Page, Sample));

        Assert.Contains("<h2>Is this your account?</h2>", asked);
        Assert.Contains($"<strong>{Bills}</strong> <span class=\"muted\">Knab · 1 December 2026 up to and including 20 December 2026 · 5 payments</span>", asked);
        Assert.Contains("value=\"Knab 6789\"", asked);
        Assert.Contains("<option value=\"Personal\" selected=\"selected\">", asked);
        Assert.Contains("Choose the file again, then press Add and import.", asked);
        Assert.DoesNotContain("Not saved", asked);
        Assert.DoesNotContain("savebar", asked);
        AssertNoLooseBrace(asked);
        Assert.Contains("A personal account needs that person in the budget first.", asked);
        Assert.Empty(Store.Accounts());

        var refused = await Read(await TemporaryHost.Upload(browser, Page, Sample, Account("Lasten", "")));

        Assert.Contains($"Choose the kind of account {Bills}.", refused);
        Assert.Contains("value=\"Lasten\"", refused);
        Assert.Empty(Store.Accounts());

        var read = await Read(await TemporaryHost.Upload(browser, Page, Sample, Account("Lasten", "Bills")));

        Assert.Contains("Rows in the file: <strong>5</strong>", read);
        AssertNoLooseBrace(read);
        Assert.Equal(("Lasten", AccountKind.Bills, "joint"),
            Store.Accounts().Select(account => (account.Name, account.Kind, account.Owner)).Single());
    }

    [Fact]
    public async Task Two_new_bills_accounts_in_one_file_are_refused_and_no_account_is_saved()
    {
        var browser = await SignedIn();
        const string second = Second;
        var file = Csv(Row("T1", "01-12-2026", "10,00"), Row("T2", "02-12-2026", "20,00").Replace(Bills + ";", second + ";"));

        var page = await Read(await TemporaryHost.Upload(browser, Page, file,
            [.. Account("Lasten", "Bills"), ("accounts[1].Number", second), ("accounts[1].Name", "Tweede"),
                ("accounts[1].Kind", "Bills"), ("accounts[1].Owner", "joint")]));

        Assert.Contains("Only one account can have the kind Savings for bills.", page);
        Assert.Empty(Store.Accounts());
    }

    [Fact]
    public async Task A_new_bills_account_in_a_file_takes_over_and_the_page_says_so()
    {
        var browser = await SignedIn();
        AddAccount("NL00TEST0000000005", "Oud");

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(Row("T1", "01-12-2026", "10,00")),
            Account("Lasten", "Bills")));

        Assert.Matches("<section class=\"news \" role=\"status\">\\s*<h3>Lasten is now used for this, not Oud\\.</h3>", page);
        var stored = Store.Accounts().Single(account => account.Number == Bills).Id;
        Assert.Equal(stored, _host.Services.GetRequiredService<BalanceStore>().BillsAccount);
    }

    [Fact]
    public async Task Three_files_of_three_accounts_give_three_rows_and_store_all_payments()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        Store.AddAccount(Second, "Joint", AccountKind.Joint, "joint");
        Store.AddAccount(Third, "Sparen", AccountKind.Pot, "joint");

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
        [
            ("c.csv", Csv(Row("C1", "03-12-2026", "30,00").Replace(Bills + ";", Third + ";"))),
            ("a.csv", Csv(Row("A1", "01-12-2026", "10,00"), Row("A2", "02-12-2026", "11,00"))),
            ("b.csv", Csv(Row("B1", "02-12-2026", "20,00").Replace(Bills + ";", Second + ";"))),
        ]));

        Assert.Equal(["Lasten …6789", "Joint …0005", "Sparen …0006"], Names(page));
        Assert.Equal(["Done", "Done", "Done"], Statuses(page));
        Assert.Contains("1 December 2026 up to and including 2 December 2026 · 2 new", page);
        Assert.DoesNotContain("a.csv", page);
        Assert.Equal(4, Store.Unplaced().Count);
        Assert.Single(Regex.Matches(page, "class=\"button\""));
    }

    [Fact]
    public async Task An_import_without_questions_points_to_the_overview()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        AddRules();
        var mortgage = Row("A1", "01-12-2026", "1234,56").Replace("NL00TEST0000000003", "NL00TEST0000000002");

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(mortgage)));

        Assert.Contains("<a class=\"button\" href=\"/\">Go to the overview</a>", page);
        Assert.DoesNotContain("First your own accounts", page);
    }

    [Fact]
    public async Task With_own_accounts_and_other_questions_open_only_the_own_accounts_have_the_button()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        var savings = $"{Bills};01-12-2026;EUR;Afschrijvingen;10,00;1000001;S. Voorbeeld;Overboeking;Sparen;;;T1";

        var page = await Read(await TemporaryHost.Upload(browser, Page, Csv(savings, Row("A1", "02-12-2026", "11,00"))));

        Assert.Contains("<a class=\"button\" href=\"/transacties/eigen-rekeningen\">Confirm own accounts</a>", page);
        Assert.Contains("href=\"/transacties?toon=te-doen\">Other questions: ", page);
        Assert.Single(Regex.Matches(page, "class=\"button\""));
    }

    [Fact]
    public async Task A_file_that_is_not_a_statement_is_named_and_the_others_are_saved()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        Store.AddAccount(Second, "Joint", AccountKind.Joint, "joint");

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
        [
            ("a.csv", Csv(Row("A1", "01-12-2026", "10,00"))),
            ("notes.csv", "Name\nSample"),
            ("b.csv", Csv(Row("B1", "02-12-2026", "20,00").Replace(Bills + ";", Second + ";"))),
        ], ("notCsv", "photo.jpg"), ("tooLarge", "years.csv")));

        Assert.Equal(["Lasten …6789", "Joint …0005", "notes.csv", "photo.jpg", "years.csv"], Names(page));
        Assert.Equal(["Done", "Done", "Not saved", "Not saved", "Not saved"], Statuses(page));
        Assert.Contains("It reads the export of Knab and of ING.", page);
        Assert.Contains("This is not a CSV file. Nothing is saved.", page);
        Assert.Contains("This file is larger than 10 MB, so nothing is saved.", page);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task An_unknown_account_is_asked_for_its_file_only_and_the_others_are_saved()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        Store.AddAccount(Second, "Joint", AccountKind.Joint, "joint");
        (string, string)[] files =
        [
            ("a.csv", Csv(Row("A1", "01-12-2026", "10,00"))),
            ("new.csv", Csv(Row("N1", "02-12-2026", "20,00").Replace(Bills + ";", Third + ";"))),
            ("b.csv", Csv(Row("B1", "03-12-2026", "30,00").Replace(Bills + ";", Second + ";"))),
        ];

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page, files));

        Assert.Equal(["Lasten …6789", "Joint …0005"], Names(page));
        Assert.Equal(["Done", "Done"], Statuses(page));
        Assert.True(page.IndexOf("<h2>Imported</h2>", StringComparison.Ordinal)
            < page.IndexOf("<h2>Is this your account?</h2>", StringComparison.Ordinal));
        Assert.Contains("data-waiting=\"1\"", page);
        Assert.Contains($"<strong>{Third}</strong>", page);
        Assert.Single(Regex.Matches(page, "class=\"newaccount\""));
        Assert.Single(Regex.Matches(page, "<button>Add and import</button>"));
        Assert.DoesNotContain("Not saved", page);
        Assert.Equal(2, Store.Unplaced().Count);

        var again = await Read(await TemporaryHost.UploadFiles(browser, Page, [files[1]],
            ("accounts[0].Number", Third), ("accounts[0].Name", "Sparen"), ("accounts[0].Kind", "Pot"),
            ("accounts[0].Owner", "joint")));

        Assert.Equal(["Sparen …0006"], Names(again));
        Assert.Equal(["Done"], Statuses(again));
    }

    [Fact]
    public async Task Two_unknown_accounts_have_a_row_each_and_a_refused_file_beside_them_is_named()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        var ing = "\"Date\";\"Name / Description\";\"Account\";\"Counterparty\";\"Code\";\"Debit/credit\";\"Amount (EUR)\";\"Transaction type\";\"Notifications\"\n" +
            "\"20261204\";\"Voorbeeld Water\";\"NL00TEST0000000007\";\"NL00TEST0000000003\";\"GT\";\"Debit\";\"12,00\";\"Online Banking\";\"Termijn\"";

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
        [
            ("known.csv", Csv(Row("A1", "01-12-2026", "10,00"))),
            ("knab.csv", Csv(Row("N1", "02-12-2026", "20,00").Replace(Bills + ";", Third + ";"))),
            ("again.csv", Csv(Row("N1", "02-12-2026", "20,00").Replace(Bills + ";", Third + ";"),
                Row("N2", "05-12-2026", "21,00").Replace(Bills + ";", Third + ";"))),
            ("ing.csv", ing),
            ("notes.csv", "Name\nSample"),
        ]));

        Assert.Equal(["Lasten …6789", "notes.csv"], Names(page));
        Assert.Equal(["Done", "Not saved"], Statuses(page));
        Assert.Contains("<h2>Are these your accounts?</h2>", page);
        Assert.Contains("Knab · 2 December 2026 up to and including 5 December 2026 · 2 payments", page);
        Assert.Contains("ING · 4 December 2026 up to and including 4 December 2026 · 1 payment<", page);
        Assert.Contains("value=\"ING 0007\"", page);
        Assert.Contains("data-waiting=\"1,2,3\"", page);
        Assert.Equal(2, Regex.Matches(page, "class=\"newaccount\"").Count);
        Assert.Single(Regex.Matches(page, "<button>Add and import</button>"));
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task Not_my_account_leaves_the_file_out_without_an_error()
    {
        var browser = await SignedIn();
        var other = Csv(Row("N1", "02-12-2026", "20,00").Replace(Bills + ";", Third + ";"));
        (string, string)[] files = [("mine.csv", Sample), ("other.csv", other)];

        var left = await Read(await TemporaryHost.UploadFiles(browser, Page, files, ("leave", Third)));

        Assert.Equal(["other.csv"], Names(left));
        Assert.Equal(["Left out"], Statuses(left));
        Assert.DoesNotContain("role=\"alert\"", left);
        Assert.Contains($"<input type=\"hidden\" name=\"left\" value=\"{Third}\">", left);
        Assert.Contains("<h2>Is this your account?</h2>", left);
        Assert.Empty(Store.Accounts());

        var added = await Read(await TemporaryHost.UploadFiles(browser, Page, files,
            [.. Account("Lasten", "Bills"), ("left", Third)]));

        Assert.Equal(["Done", "Left out"], Statuses(added));
        Assert.Equal(Bills, Assert.Single(Store.Accounts()).Number);
        Assert.Equal(5, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_personal_account_is_suggested_for_the_person_of_the_user()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Joint", AccountKind.Joint, "joint");
        _host.Services.GetRequiredService<Users>().SetPerson($"aad:{FakeMicrosoft.Tenant}:{Listed}", "Sam");

        var page = await Read(await TemporaryHost.Upload(browser, Page,
            Csv(Row("N1", "02-12-2026", "20,00").Replace(Bills + ";", Third + ";"))));

        Assert.Contains("<option value=\"Sam\" selected=\"selected\">", page);
    }

    [Fact]
    public async Task A_user_without_a_person_chooses_whose_personal_account_it_is()
    {
        var browser = await SignedIn();
        var users = _host.Services.GetRequiredService<Users>();
        users.Add("aad:test:robin", "Robin", DateTimeOffset.UnixEpoch);
        users.SetPerson("aad:test:robin", "Robin");

        var page = await Read(await TemporaryHost.Upload(browser, Page, Sample));
        var whose = Regex.Match(page, "<select name=\"accounts\\[0\\]\\.Owner\".*?</select>", RegexOptions.Singleline).Value;

        Assert.Contains("Choose whose account", whose);
        Assert.Contains("value=\"Robin\"", whose);
        Assert.DoesNotContain("selected", whose);
    }

    [Fact]
    public async Task A_name_that_exists_already_is_refused_and_keeps_what_was_filled_in()
    {
        var browser = await SignedIn();
        AddAccount(Second, "Lasten");

        var page = await Read(await TemporaryHost.Upload(browser, Page, Sample, Account("lasten", "Pot")));

        Assert.Contains("There is already an account with the name lasten. Give another name.", page);
        Assert.Contains("value=\"lasten\"", page);
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task Without_the_file_the_page_keeps_the_question_and_what_was_filled_in()
    {
        var browser = await SignedIn();
        (string, string)[] facts =
        [
            ("accounts[0].Bank", "Knab"), ("accounts[0].First", "2026-12-01"), ("accounts[0].Last", "2026-12-20"),
            ("accounts[0].Payments", "5"),
        ];

        var page = await Read(await TemporaryHost.Upload(browser, Page, null, [.. Account("Lasten", "Bills"), .. facts]));

        Assert.Contains("Nothing is added yet.", page);
        Assert.Single(Regex.Matches(page, "Choose the file again"));
        Assert.Contains("Knab · 1 December 2026 up to and including 20 December 2026 · 5 payments", page);
        Assert.Contains("value=\"Lasten\"", page);
        Assert.Contains("<option value=\"Bills\" selected=\"selected\">", page);
        Assert.Empty(Store.Accounts());
    }

    [Fact]
    public async Task An_account_that_the_joint_account_pays_is_not_suggested_as_personal()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Joint", AccountKind.Joint, "joint");
        await TemporaryHost.Upload(browser, Page,
            Csv(Row("T1", "01-12-2026", "10,00").Replace("NL00TEST0000000003", Third).Replace("Incasso", "Overboeking")));

        var page = await Read(await TemporaryHost.Upload(browser, Page,
            Csv(Row("N1", "02-12-2026", "20,00").Replace(Bills + ";", Third + ";"))));

        Assert.Contains("<option value=\"Pot\" selected=\"selected\">", page);
    }

    [Fact]
    public async Task The_same_file_twice_in_one_go_is_stored_once_and_the_second_says_nothing_new()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        var file = Csv(Row("T1", "01-12-2026", "10,00"), Row("T2", "02-12-2026", "20,00"));

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page, [("a.csv", file), ("copy.csv", file)]));

        Assert.Equal(["Done", "Nothing new"], Statuses(page));
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_transfer_that_is_in_both_files_is_a_transfer_on_both_sides_and_in_no_budget_line()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");

        await TemporaryHost.UploadFiles(browser, Page,
        [
            ("a.csv", Csv(Row("A1", "01-12-2026", "50,00").Replace("NL00TEST0000000003", Third))),
            ("b.csv", Csv($"{Third};01-12-2026;EUR;Bijschrijvingen;50,00;{Bills};Lasten;Overboeking;Sparen;;;B1")),
        ], ("accounts[0].Number", Third), ("accounts[0].Name", "Sparen"), ("accounts[0].Kind", "Pot"),
            ("accounts[0].Owner", "joint"));

        Assert.Empty(Store.Unplaced());
        Assert.All(Store.Payments(), payment => Assert.All(payment.Parts, part => Assert.Null(part.LineId)));
        Assert.Equal(2, Store.Payments().Count);
    }

    [Fact]
    public async Task A_gap_that_another_file_of_the_same_go_fills_is_not_warned_about()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        await TemporaryHost.Upload(browser, Page, Csv(Row("T3", "20-12-2026", "30,00")));

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
        [
            ("b.csv", Csv(Row("T2", "08-12-2026", "20,00"), Row("T4", "15-12-2026", "20,00"))),
            ("a.csv", Csv(Row("T1", "01-12-2026", "10,00"))),
        ]));

        Assert.DoesNotContain("There is a gap between the files", page);
    }

    [Fact]
    public async Task More_than_20_files_are_refused_and_nothing_is_saved()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
            [.. Enumerable.Range(1, 21).Select(number => ($"{number}.csv", Csv(Row($"T{number}", "01-12-2026", "1,00"))))]));

        Assert.Contains("Choose at most 20 files at once. Nothing is saved.", page);
        Assert.Empty(Store.Unplaced());
    }

    private static string[] Names(string page) => [.. FileRow().Matches(page)
        .Select(match => Space().Replace(Tag().Replace(match.Groups["name"].Value, " "), " ").Trim())];

    private static string[] Statuses(string page) =>
        [.. FileRow().Matches(page).Select(match => match.Groups["status"].Value)];

    [GeneratedRegex("<p class=\"file\">\\s*<strong>(?<name>.*?)</strong>\\s*<span class=\"[a-z]*\">(?<status>[^<]*)</span>", RegexOptions.Singleline)]
    private static partial Regex FileRow();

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
    public async Task Warnings_above_the_limit_of_messages_are_behind_one_click()
    {
        var browser = await SignedIn();
        AddAccount(Bills, "Lasten");
        var full = Csv([.. Enumerable.Range(1, 2000).Select(number => Row($"F{number}", "01-03-2026", "1,00"))]);

        var page = await Read(await TemporaryHost.UploadFiles(browser, Page,
        [
            ("a.csv", Csv(Row("T1", "01-01-2026", "10,00"))),
            ("full.csv", full),
            ("b.csv", Csv(Row("T2", "01-05-2026", "20,00"))),
        ]));

        var more = page.IndexOf("<summary>1 more message</summary>", StringComparison.Ordinal);
        Assert.InRange(page.IndexOf("Payments may be missing", StringComparison.Ordinal), 0, more);
        Assert.Equal(2, Regex.Matches(page, "<h3>There is a gap between the files</h3>").Count);
        Assert.True(page.LastIndexOf("There is a gap between the files", StringComparison.Ordinal) > more);
    }

    [Fact]
    public async Task A_warning_about_missing_payments_comes_before_the_news_about_the_account_for_bills()
    {
        var browser = await SignedIn();
        AddAccount("NL00TEST0000000005", "Oud");
        var full = Csv([.. Enumerable.Range(1, 2000).Select(number => Row($"T{number}", "01-12-2026", "1,00"))]);

        var page = await Read(await TemporaryHost.Upload(browser, Page, full, Account("Lasten", "Bills")));

        var warning = page.IndexOf("Payments may be missing", StringComparison.Ordinal);
        var news = page.IndexOf("Lasten is now used for this, not Oud.", StringComparison.Ordinal);
        Assert.InRange(warning, 0, news);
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

        Assert.Contains("This file is larger than 10 MB, so nothing is saved.", page);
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

    [GeneratedRegex("<details class=\"behind bank\"[^>]*>.*?</details>", RegexOptions.Singleline)]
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
