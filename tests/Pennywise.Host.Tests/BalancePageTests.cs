using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BalancePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Joint = "NL00TEST0123456789";
    private const string Page = "/rekeningen";
    private const string TypePage = "/rekeningen/saldi";

    private static readonly DateOnly Today = new(2026, 12, 31);

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();
    private long _joint;
    private long _savings;
    private long _food;

    public BalancePageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    [Fact]
    public async Task Three_typed_balances_are_saved_at_once_and_undo_takes_them_away()
    {
        var browser = await SignedIn();

        var saved = await Save(browser, "2026-12-31", "1.000,00", "500,00", "20");

        var page = await Get(browser, saved.Headers.Location!.OriginalString);
        Assert.Contains("Saved: 3 balances of 31 December 2026.", page);
        Assert.Contains("€ 1.520<small>,00</small> on 1 January, € 1.520<small>,00</small> now", page);
        Assert.Equal(3, Balances.Typed().Count);

        var key = Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        var undone = await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Undo", ("key", key));

        Assert.Contains("Undone: 3 balances of 31 December 2026 are removed.",
            await Get(browser, undone.Headers.Location!.OriginalString));
        Assert.Empty(Balances.Typed());
    }

    [Fact]
    public async Task An_empty_field_is_left_out_and_the_sum_says_so()
    {
        var browser = await SignedIn();
        Import((new(2026, 6, 1), 300m), (new(2026, 7, 1), -120m));

        await Save(browser, "2026-12-31", "1.000,00", "500,00", "");
        var page = await Get(browser, Page);

        Assert.Equal(2, Balances.Typed().Count);
        Assert.Contains("1 account has no balance and is not in the sum.", page);
        Assert.Contains($"<a href=\"/rekeningen/saldi?rekening={_food}\">Type a balance</a>", page);
        Assert.Matches("<span class=\"nm\">Joint account<small>pays the bills</small></span><span class=\"n was\">€ 820<small>,00</small></span><span class=\"n now\">€ 1.000<small>,00</small></span><span class=\"n diff\">\\+ € 180<small>,00</small></span>", page);
        Assert.Contains("€ 1.320<small>,00</small> on 1 January, € 1.500<small>,00</small> now", page);
    }

    [Fact]
    public async Task A_second_balance_is_shown_with_what_has_no_payment_and_a_wrong_one_can_be_removed()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_joint, new(2026, 1, 31), 1000, User));
        Balances.Add(new Balance(_joint, new(2026, 7, 1), 1012.40m, User));

        var page = await Get(browser, Page);

        Assert.Contains("counted € 1.000,00, so € 12,40 has no payment", page);
        var wrong = Balances.Typed()[1].Id;
        var removed = await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Remove", ("id", $"{wrong}"));
        page = await Get(browser, removed.Headers.Location!.OriginalString);
        Assert.Contains("Removed: the balance of Joint account of 1 July 2026, € 1.012,40.", page);
        Assert.DoesNotContain("has no payment", page);
        Assert.Single(Balances.Typed());

        var key = Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Undo", ("key", key));

        Assert.Equal(2, Balances.Typed().Count);
    }

    [Theory]
    [InlineData("2026-12-31", "much", "This is not an amount. Type for example 1.234,50.")]
    [InlineData("2026-12-31", "", "Type at least one balance.")]
    [InlineData("2027-01-01", "10", "Choose a date that is not after today.")]
    public async Task A_form_that_cannot_be_saved_keeps_what_was_typed_and_says_why(string date, string typed, string message)
    {
        var browser = await SignedIn();

        var response = await Save(browser, date, typed, "", "");

        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains($"role=\"alert\">{message}</p>", page);
        if (typed.Length > 0)
            Assert.Contains($"value=\"{typed}\"", page);
        Assert.Empty(Balances.Typed());
    }

    [Fact]
    public async Task The_form_shows_what_is_counted_for_the_chosen_date()
    {
        var browser = await SignedIn();
        Import((new(2026, 6, 1), 300m));
        Balances.Add(new Balance(_joint, Today, 1000, User));

        var page = await Get(browser, TypePage);

        Assert.Contains("<small>counted: € 1.000,00</small>", page);
        var earlier = await TemporaryHost.Submit(browser, TypePage, "/rekeningen/saldi?handler=Count", ("date", "2026-01-01"));
        Assert.Contains("<small>counted: € 700,00</small>",
            WebUtility.HtmlDecode(await earlier.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task An_expired_form_saves_nothing_and_says_so()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(TypePage,
            new FormUrlEncodedContent(new Dictionary<string, string> { [$"amounts[{_joint}]"] = "10" }));

        Assert.Equal("/rekeningen/saldi?fout=verlopen", response.Headers.Location!.OriginalString);
        Assert.Contains("The page had expired. Nothing is saved.", await Get(browser, "/rekeningen/saldi?fout=verlopen"));
        Assert.Empty(Balances.Typed());
    }

    private Task<HttpResponseMessage> Save(HttpClient browser, string date, string joint, string savings, string food) =>
        TemporaryHost.Submit(browser, TypePage, TypePage, ("date", date), ($"amounts[{_joint}]", joint),
            ($"amounts[{_savings}]", savings), ($"amounts[{_food}]", food));

    private void Import(params (DateOnly Date, decimal Amount)[] rows) => Transactions.Import(
        rows.Select((row, index) => new BankTransaction(
            Joint, $"ref-{index}", row.Date, row.Amount, "NL00TEST0000000001", "Sample shop", "Card", "Sample", null, null))
            .ToList(),
        "knab.csv", User);

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        _joint = Transactions.AddAccount(Joint, "Joint account", AccountKind.Joint, "joint");
        _savings = Transactions.AddAccount("1000001", "Savings", AccountKind.Pot, "joint");
        _food = Transactions.AddAccount("1000002", "Food", AccountKind.Pot, "joint");
        return browser;
    }
}
