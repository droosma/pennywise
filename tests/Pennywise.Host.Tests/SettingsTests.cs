using System.Net;
using System.Text.RegularExpressions;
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

        Assert.Contains("Saved.", shown);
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

    [Fact]
    public async Task A_personal_reserve_is_asked_about_only_when_it_is_paid_through_the_joint_account()
    {
        var browser = await SignedIn();
        var marked = AddOwnReserve("Glasses", through: true);
        var unmarked = AddOwnReserve("Bicycle", through: false);

        var page = await Read(await browser.GetAsync(Page));

        Assert.Contains($"name=\"Reserves[{marked}]\"", page);
        Assert.DoesNotContain($"name=\"Reserves[{unmarked}]\"", page);

        var saved = await Save(browser, ("Seen", "0"), ("Buffer", "250"), ($"Reserves[{marked}]", "70"));
        var shown = await Read(await browser.GetAsync(saved.Headers.Location));

        Assert.Contains($"name=\"Reserves[{marked}]\" value=\"70,00\"", shown);
        Assert.Equal(new ReserveStart(BudgetForms.Today(TimeProvider.System), 70m), Balances.ReserveStarts()[marked]);
    }

    private long AddOwnReserve(string name, bool through) => Budget.AddLine(new NewLine("Sam", "Care", name, null,
        LineKind.Reserve, new AmountVersion(120m, Rhythm.Yearly, null), through), User);

    [Theory]
    [InlineData("Buffer", "-1", "A buffer cannot be below zero.")]
    [InlineData("Buffer", "veel", "This is not an amount.")]
    [InlineData("Reserve", "200,01", "This is more than a full year. Enter at most € 200,00.")]
    [InlineData("Reserve", "-5", "An amount cannot be below zero.")]
    [InlineData("Reserve", "", "Enter an amount.")]
    [InlineData("Due", "13", "Choose a month from the list.")]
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

        Assert.Matches($"name=\"{Regex.Escape(name)}\"[^>]*aria-invalid=\"true\"", page);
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

        Assert.Contains("were changed while you were busy. Nothing is saved.", page);
        Assert.Contains("name=\"Buffer\" value=\"300,00\"", page);
        Assert.Equal(300m, Balances.Buffer);
    }

    [Fact]
    public async Task A_set_aside_amount_that_did_not_change_keeps_its_date_also_after_a_lower_year()
    {
        var browser = await SignedIn();
        var reserve = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var start = new ReserveStart(new DateOnly(2026, 1, 1), 200m);
        Balances.Save(new PotSettings(250m, new Dictionary<long, ReserveStart> { [reserve] = start },
            new Dictionary<long, int?>()), 0);
        Budget.ChangeAmount(reserve, new AmountVersion(100m, Rhythm.Yearly, new DateOnly(2026, 2, 1)), null, User);

        var saved = await Save(browser, ("Seen", "1"), ("Buffer", "260"), ($"Reserves[{reserve}]", "200,00"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(start, Balances.ReserveStarts()[reserve]);
    }

    [Fact]
    public async Task Saving_only_the_buffer_keeps_what_was_paid_from_a_reserve()
    {
        var browser = await SignedIn();
        var reserve = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var today = BudgetForms.Today(TimeProvider.System);
        var used = $"Used on {Dutch.Date(today)}: € 75,00";
        Pay(reserve, -75m, today);
        Balances.Add(new Balance(Transactions.Accounts().Single().Id, today, 1000m, User));
        Assert.Contains(used, await Read(await browser.GetAsync("/")));

        var shown = await SaveOpened(browser, ("Buffer", "300"));

        Assert.Contains("Saved.", shown);
        Assert.Equal(300m, Balances.Buffer);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Contains(used, await Read(await browser.GetAsync("/")));
    }

    [Fact]
    public async Task Saving_only_the_month_of_a_bill_keeps_the_doubt_about_a_reserve()
    {
        var browser = await SignedIn();
        Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        var bill = Add("Verzekering", LineKind.Bill, 600m, Rhythm.Yearly);
        AddBalance();

        await SaveOpened(browser, ($"Due[{bill}]", "3"));

        Assert.Equal(3, Balances.DueMonths()[bill]);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Contains("Nobody said what is already set aside for Ongedierte", await Read(await browser.GetAsync("/")));
    }

    [Fact]
    public async Task A_tick_confirms_the_shown_amount_and_takes_the_doubt_away()
    {
        var browser = await SignedIn();
        var reserve = Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        AddBalance();
        var tick = $"<input type=\"checkbox\" name=\"Confirmed\" value=\"{reserve}\"";
        Assert.Contains(tick, await Read(await browser.GetAsync(Page)));

        var shown = await SaveOpened(browser, ("Confirmed", $"{reserve}"));

        Assert.Contains("Saved.", shown);
        Assert.DoesNotContain(tick, shown);
        Assert.Equal(new ReserveStart(BudgetForms.Today(TimeProvider.System), 200m), Balances.ReserveStarts()[reserve]);
        Assert.DoesNotContain("Nobody said what is already set aside", await Read(await browser.GetAsync("/")));
    }

    [Fact]
    public async Task A_save_without_a_change_writes_nothing()
    {
        var browser = await SignedIn();
        Add("Ongedierte", LineKind.Reserve, 200m, Rhythm.Yearly);
        Add("Verzekering", LineKind.Bill, 600m, Rhythm.Yearly);

        var shown = await SaveOpened(browser);

        Assert.Contains("Nothing changed.", shown);
        Assert.Equal(0, Balances.Revision);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Empty(Balances.DueMonths());
    }

    [Fact]
    public async Task A_form_that_expired_says_to_try_again()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("The page had expired", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    private long Add(string name, LineKind kind, decimal amount, Rhythm rhythm, string owner = "joint") => Budget.AddLine(
        new NewLine(owner, "Wonen", name, null, kind, new AmountVersion(amount, rhythm, null)), User);

    private void AddBalance()
    {
        var account = Transactions.AddAccount("NL00TEST0123456789", "Lasten", AccountKind.Bills, "joint");
        Balances.Add(new Balance(account, BudgetForms.Today(TimeProvider.System), 1000m, User));
    }

    private void Pay(long line, decimal amount = -300m, DateOnly? date = null)
    {
        Transactions.AddAccount("NL00TEST0123456789", "Lasten", AccountKind.Bills, "joint");
        var payment = Transactions.Import(
            [new BankTransaction("NL00TEST0123456789", "T1", date ?? new DateOnly(2026, 6, 1), amount, "", "Voorbeeld", "", "", null, null)],
            "knab.csv", User).Added.Single();
        Transactions.Place(payment.Id, new Placement.OnLines([(line, amount)]), new PlacedBy.Person(User));
    }

    private static Task<HttpResponseMessage> Save(HttpClient browser, params (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, Page, Page, fields);

    private static async Task<string> SaveOpened(HttpClient browser, params (string Name, string Value)[] changes)
    {
        var page = await Read(await browser.GetAsync(Page));
        var fields = Regex.Matches(page, "<input[^>]*type=\"(?:hidden|text)\"[^>]*name=\"(?!__)([^\"]+)\" value=\"([^\"]*)\"")
            .Select(input => (input.Groups[1].Value, input.Groups[2].Value))
            .Concat(Regex.Matches(page, "<select name=\"([^\"]+)\"[^>]*>(.*?)</select>", RegexOptions.Singleline)
                .Select(select => (select.Groups[1].Value,
                    Regex.Match(select.Groups[2].Value, "value=\"(\\d+)\" selected").Groups[1].Value)))
            .ToDictionary(field => field.Item1, field => field.Item2);
        foreach (var (name, value) in changes)
            fields[name] = value;

        var saved = await Save(browser, [.. fields.Select(field => (field.Key, field.Value))]);
        return await Read(await browser.GetAsync(saved.Headers.Location));
    }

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
