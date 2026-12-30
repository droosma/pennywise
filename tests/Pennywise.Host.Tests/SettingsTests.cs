using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class SettingsTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Page = "/instellingen";

    private readonly TemporaryHost _host = new();

    public SettingsTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task The_start_page_says_that_it_needs_a_bills_account_until_one_is_chosen()
    {
        var browser = await SignedIn();
        var account = Transactions.AddAccount("NL00TEST0123456789", "Lasten", AccountKind.Joint, "joint");

        var before = await Read(await browser.GetAsync("/"));
        await Save(browser, ("Seen", "0"), ("Buffer", "250"), ("BillsAccount", $"{account}"));
        var after = await Read(await browser.GetAsync("/"));

        Assert.Contains("Choose the bills account", before);
        Assert.DoesNotContain("Choose the bills account", after);
        Assert.Equal(account, Balances.BillsAccount);
    }

    [Fact]
    public async Task A_reserve_starts_at_a_full_year_and_only_an_unpaid_bill_asks_for_its_month()
    {
        var browser = await SignedIn();
        var reserve = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var unpaid = Add("Verzekering", LineKind.Bill, 600m, Rhythm.Yearly);
        var paid = Add("Belasting", LineKind.Bill, 300m, Rhythm.Yearly);
        var monthly = Add("Water", LineKind.Bill, 20m, Rhythm.Monthly);
        Pay(paid);

        var page = await Read(await browser.GetAsync(Page));

        Assert.Contains($"name=\"Reserves[{reserve}]\" value=\"200,00\"", page);
        Assert.Contains($"name=\"Due[{unpaid}]\"", page);
        Assert.DoesNotContain($"name=\"Due[{paid}]\"", page);
        Assert.DoesNotContain($"name=\"Due[{monthly}]\"", page);
        Assert.Contains("name=\"Buffer\" value=\"250,00\"", page);

        var saved = await Save(browser, ("Seen", "0"), ("Buffer", "300"), ($"Reserves[{reserve}]", "150"), ($"Due[{unpaid}]", "3"));
        var shown = await Read(await browser.GetAsync(saved.Headers.Location));

        Assert.Contains("Opgeslagen.", shown);
        Assert.Contains($"name=\"Reserves[{reserve}]\" value=\"150,00\"", shown);
        Assert.Contains("<option value=\"3\" selected=\"selected\">March</option>", shown);
        Assert.Equal(300m, Balances.Buffer);
        Assert.Equal(new ReserveStart(BudgetForms.Today(TimeProvider.System), 150m), Balances.ReserveStarts()[reserve]);
        Assert.Equal(3, Balances.DueMonths()[unpaid]);
    }

    [Fact]
    public async Task Only_running_lines_of_the_joint_budget_are_asked_about()
    {
        var browser = await SignedIn();
        var running = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var ownReserve = Add("Fiets", LineKind.Reserve, 120m, Rhythm.Yearly, User);
        var ownBill = Add("Sportclub", LineKind.Bill, 240m, Rhythm.Yearly, User);
        var stopped = Add("Tuin", LineKind.Reserve, 300m, Rhythm.Yearly);
        Budget.StopLine(stopped, BudgetForms.Today(TimeProvider.System), User);

        var page = await Read(await browser.GetAsync(Page));

        Assert.Contains($"name=\"Reserves[{running}]\"", page);
        foreach (var id in new[] { ownReserve, ownBill, stopped })
        {
            Assert.DoesNotContain($"name=\"Reserves[{id}]\"", page);
            Assert.DoesNotContain($"name=\"Due[{id}]\"", page);
        }
    }

    [Theory]
    [InlineData("Buffer", "-1", "Een buffer kan niet onder nul zijn.")]
    [InlineData("Buffer", "veel", "Dit is geen bedrag.")]
    [InlineData("Reserve", "200,01", "Dit is meer dan een heel jaar. Vul hooguit € 200,00 in.")]
    [InlineData("Reserve", "-5", "Een bedrag kan niet onder nul zijn.")]
    [InlineData("Reserve", "", "Vul een bedrag in.")]
    [InlineData("Due", "13", "Kies een maand uit de lijst.")]
    [InlineData("BillsAccount", "99", "Kies een rekening uit de lijst.")]
    public async Task A_wrong_value_is_refused_at_its_field_and_nothing_is_saved(string field, string value, string message)
    {
        var browser = await SignedIn();
        var reserve = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var bill = Add("Verzekering", LineKind.Bill, 600m, Rhythm.Yearly);
        var name = field switch { "Reserve" => $"Reserves[{reserve}]", "Due" => $"Due[{bill}]", _ => field };
        var fields = new Dictionary<string, string>
        {
            ["Seen"] = "0", ["Buffer"] = "100", [$"Reserves[{reserve}]"] = "100", [$"Due[{bill}]"] = "3",
        };
        fields[name] = value;

        var page = await Read(await Save(browser, [.. fields.Select(pair => (pair.Key, pair.Value))]));

        Assert.Matches($"name=\"{System.Text.RegularExpressions.Regex.Escape(name)}\"[^>]*aria-invalid=\"true\"", page);
        Assert.Contains($"<p class=\"error\">{message}", page);
        Assert.Equal(0, Balances.Revision);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Empty(Balances.DueMonths());
    }

    [Fact]
    public async Task A_form_that_is_behind_saves_nothing_and_shows_what_is_stored()
    {
        var browser = await SignedIn();
        await Save(browser, ("Seen", "0"), ("Buffer", "300"));

        var page = await Read(await Save(browser, ("Seen", "0"), ("Buffer", "10")));

        Assert.Contains("gewijzigd terwijl je bezig was. Er is niets opgeslagen.", page);
        Assert.Contains("name=\"Buffer\" value=\"300,00\"", page);
        Assert.Equal(300m, Balances.Buffer);
    }

    [Fact]
    public async Task A_set_aside_amount_that_did_not_change_keeps_its_date_also_after_a_lower_year()
    {
        var browser = await SignedIn();
        var reserve = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var start = new ReserveStart(new DateOnly(2026, 1, 1), 200m);
        Balances.Save(new PotSettings(250m, null, new Dictionary<long, ReserveStart> { [reserve] = start },
            new Dictionary<long, int?>()), 0);
        Budget.ChangeAmount(reserve, new AmountVersion(100m, Rhythm.Yearly, new DateOnly(2026, 2, 1)), null, User);

        var saved = await Save(browser, ("Seen", "1"), ("Buffer", "260"), ($"Reserves[{reserve}]", "200,00"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(start, Balances.ReserveStarts()[reserve]);
    }

    [Fact]
    public async Task A_form_that_expired_says_to_try_again()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("De pagina was verlopen", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    private long Add(string name, LineKind kind, decimal amount, Rhythm rhythm, string owner = "joint") => Budget.AddLine(
        new NewLine(owner, "Wonen", name, null, kind, new AmountVersion(amount, rhythm, null)), User);

    private void Pay(long line)
    {
        Transactions.AddAccount("NL00TEST0123456789", "Lasten", AccountKind.Bills, "joint");
        var payment = Transactions.Import(
            [new BankTransaction("NL00TEST0123456789", "T1", new DateOnly(2026, 6, 1), -300m, "", "Voorbeeld", "", "", null, null)],
            "knab.csv", User).Added.Single();
        Transactions.Place(payment.Id, new Placement.OnLines([(line, -300m)]), new PlacedBy.Person(User));
    }

    private static Task<HttpResponseMessage> Save(HttpClient browser, params (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, Page, Page, fields);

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
