using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class IngImportTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/inlezen";
    private const string Joint = "NL00TEST0123456789";
    private const string Own = "NL00TEST0000000011";

    private const string Ing =
        "\"Date\";\"Name / Description\";\"Account\";\"Counterparty\";\"Code\";\"Debit/credit\";\"Amount (EUR)\";" +
        "\"Transaction type\";\"Notifications\";\"Resulting balance\";\"Tag\"";

    private const string Knab =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public IngImportTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private static string Row(string date, string amount, string balance, string side = "Debit",
        string counter = "NL00TEST0000000012", string name = "Bakker") =>
        $"\"{date}\";\"{name}\";\"{Own}\";\"{counter}\";\"GT\";\"{side}\";\"{amount}\";\"Online Banking\";\"\";\"{balance}\";\"\"";

    private static string File(params string[] rows) => string.Join("\n", rows.Prepend(Ing));

    private static readonly string June = File(
        Row("20260630", "4,50", "91,00"), Row("20260630", "4,50", "95,50"));

    private static readonly string July = File(
        Row("20260701", "1,00", "90,00"), Row("20260630", "4,50", "91,00"), Row("20260630", "4,50", "95,50"));

    [Fact]
    public async Task Each_payment_is_stored_once_and_the_last_balance_is_from_the_statement()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");

        await Upload(browser, June);
        Assert.Equal(2, Store.Payments().Count);
        var again = await Upload(browser, June);
        Assert.Contains("Nothing new", again);
        await Upload(browser, July);
        await Upload(browser, June);

        Assert.Equal(3, Store.Payments().Count);
        var balances = Balances.All(Store.Accounts().Single().Id);
        Assert.Equal([91m, 90m], balances.Select(balance => balance.Amount));
        Assert.All(balances, balance => Assert.True(balance.FromStatement));
        Assert.Contains("from the statement, imported by", await browser.GetStringAsync("/rekeningen"));
    }

    [Fact]
    public async Task Two_equal_payments_of_a_file_without_a_balance_are_both_stored()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");
        var row = $"\"20260630\";\"Bakker\";\"{Own}\";\"NL00TEST0000000012\";\"GT\";\"Debit\";\"4,50\";\"Online Banking\";\"\"";
        var file = File(row, row).Replace(";\"Resulting balance\";\"Tag\"", "");

        await Upload(browser, file);
        var again = await Upload(browser, file);

        Assert.Contains("Nothing new", again);
        Assert.Equal(2, Store.Payments().Count);
    }

    [Fact]
    public async Task Two_equal_payments_that_end_on_the_same_balance_are_both_stored()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");
        var file = File(
            Row("20260630", "4,50", "91,00"), Row("20260630", "4,50", "95,50", "Credit"), Row("20260630", "4,50", "91,00"));

        await Upload(browser, file);
        var again = await Upload(browser, file);

        Assert.Contains("Nothing new", again);
        Assert.Equal(3, Store.Payments().Count);
    }

    [Fact]
    public async Task The_made_up_key_of_a_payment_is_not_shown()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");

        await Upload(browser, June);
        var page = await browser.GetStringAsync("/transacties/vragen");

        Assert.Contains("NL00TEST0000000012", page);
        Assert.DoesNotContain("ING:", page);
    }

    [Fact]
    public async Task A_later_file_corrects_the_balance_of_a_day_that_was_downloaded_in_part()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");

        await Upload(browser, File(Row("20260630", "4,50", "95,50")));
        await Upload(browser, July);

        var balances = Balances.All(Store.Accounts().Single().Id);
        Assert.Equal(
            [(new DateOnly(2026, 6, 30), 95.5m), (new DateOnly(2026, 6, 30), 91m), (new DateOnly(2026, 7, 1), 90m)],
            balances.Select(balance => (balance.Date, balance.Amount)));
    }

    [Fact]
    public async Task A_file_with_a_part_of_a_stored_day_keeps_the_balance_of_the_whole_day()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");

        await Upload(browser, June);
        await Upload(browser, File(Row("20260630", "4,50", "95,50")));

        Assert.Equal(91m, Assert.Single(Balances.All(Store.Accounts().Single().Id)).Amount);
    }

    [Fact]
    public async Task A_day_that_goes_back_to_an_earlier_balance_counts_the_last_one()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");
        var refunded = File(
            Row("20260630", "4,50", "95,50", "Credit"), Row("20260630", "4,50", "91,00"), Row("20260630", "4,50", "95,50"));

        await Upload(browser, File(Row("20260630", "4,50", "95,50")));
        await Upload(browser, June);
        await Upload(browser, refunded);
        await Upload(browser, June);
        await Upload(browser, refunded);

        var balances = Balances.All(Store.Accounts().Single().Id);
        Assert.Equal([95.5m, 91m, 95.5m], balances.Select(balance => balance.Amount));
    }

    [Fact]
    public async Task A_removed_balance_of_a_statement_does_not_come_back()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");

        await Upload(browser, June);
        Balances.Remove([Assert.Single(Balances.Typed()).Id], "aad:test:sam");
        await Upload(browser, June);

        Assert.Empty(Balances.All(Store.Accounts().Single().Id));
    }

    [Fact]
    public async Task A_balance_that_does_not_follow_saves_nothing()
    {
        var browser = await SignedIn();
        Store.AddAccount(Own, "Own", AccountKind.Personal, "joint");

        var page = await Upload(browser, File(Row("20260702", "4,50", "10,00"), Row("20260701", "4,50", "95,50")));

        Assert.Contains("Nothing is saved", page);
        Assert.Contains("Line 2:", page);
        Assert.Empty(Store.Payments());
        Assert.Empty(Balances.Typed());
    }

    [Fact]
    public async Task A_deposit_from_the_own_account_counts_once_in_a_drop_of_Knab_and_ING()
    {
        var browser = await SignedIn();
        const string person = "Sam";
        _host.Services.GetRequiredService<BudgetStore>().AddIncome(new Income(person, 2000, null), "aad:test:sam");
        Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        Store.AddAccount(Own, "Own", AccountKind.Personal, person);

        var months = new[] { ("202610", "10-2026"), ("202611", "11-2026"), ("202612", "12-2026") };
        var page = await (await TemporaryHost.UploadFiles(browser, Page,
        [
            ("ing.csv", File([.. months.Reverse().Select((month, index) => Row($"{month.Item1}01", "600,00",
                $"{400 + 600 * index},00", counter: Joint, name: "Joint account"))])),
            ("knab.csv", string.Join('\n', months.Select((month, index) =>
                $"{Joint};01-{month.Item2};EUR;Bijschrijvingen;600,00;{Own};Sam;Overboeking;Deposit;;;K{index}").Prepend(Knab))),
        ])).Content.ReadAsStringAsync();

        Assert.DoesNotContain("Not saved", page);
        var payments = Store.Payments();
        Assert.Equal(6, payments.Count);
        Assert.All(payments.Where(payment => payment.Transaction.Amount < 0),
            payment => Assert.NotNull(Assert.Single(payment.Parts).OtherAccountId));
        var came = payments.Where(payment => payment.Transaction.Amount > 0).ToList();
        Assert.All(came, payment => Assert.Empty(payment.Parts));
        var found = _host.Services.GetRequiredService<DepositReader>().Find(payments.Select(payment => payment.Id));
        Assert.Equal(came.Select(payment => payment.Id).Order(), found.Select(deposit => deposit.Payment.Id).Order());
        Assert.All(found, deposit => Assert.Equal(person, deposit.Person));
        Assert.Contains("Monthly deposit", await browser.GetStringAsync("/transacties/samen"));
    }

    [Fact]
    public async Task A_question_about_money_from_the_own_account_is_answered_as_a_deposit()
    {
        const string questions = "/transacties/vragen";
        const string person = "Sam";
        var browser = await SignedIn();
        _host.Services.GetRequiredService<BudgetStore>().AddIncome(new Income(person, 2000, null), "aad:test:sam");
        Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        Store.AddAccount(Own, "Own", AccountKind.Personal, person);
        await TemporaryHost.UploadFiles(browser, Page,
            [("knab.csv", $"{Knab}\n{Joint};01-12-2026;EUR;Bijschrijvingen;600,00;{Own};Sam;Overboeking;Deposit;;;K1")]);
        var id = Assert.Single(Store.Unplaced()).Id;

        Assert.Contains($"deposit:{person}", await browser.GetStringAsync($"{questions}?vraag={id}"));
        await TemporaryHost.Submit(browser, questions, questions, ("ids", $"{id}"), ("Other", $"deposit:{person}"));

        Assert.Empty(Store.Unplaced());
        Assert.Equal(person, Assert.Single(Assert.Single(Store.Payments()).Parts).DepositPerson);
        Assert.Empty(Store.PersonAccounts());
    }

    private static async Task<string> Upload(HttpClient browser, string file) =>
        await (await TemporaryHost.UploadFiles(browser, Page, [("ing.csv", file)])).Content.ReadAsStringAsync();

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
