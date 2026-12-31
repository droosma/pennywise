using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class PotPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Number = "NL00TEST0123456789";
    private const string User = "aad:test:sam";

    private static readonly DateOnly Today = new(2026, 12, 30);

    private readonly TemporaryHost _host = new();
    private readonly Clock _clock = new();
    private long _account;
    private int _reference;

    public PotPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task The_page_shows_the_balance_and_four_parts_of_the_same_level_with_the_rest_last()
    {
        var browser = await SignedIn();
        Sample();
        Balance(5000);

        var page = await Get(browser);

        Assert.Contains("<h1>Bills account</h1>", page);
        Assert.Contains("€ 5.000<small>,00</small>", page);
        Assert.Equal(["bill", "reserve", "buffer", "rest"], Part().Matches(page).Select(match => match.Groups[1].Value));
        Assert.Contains("For bills that are coming</span><span class=\"n\">€ 1.240<small>,00</small>", page);
        Assert.Contains("Reserved for emergencies</span><span class=\"n\">€ 400<small>,00</small>", page);
        Assert.Contains("No purpose yet</a></span><span class=\"n\">€ 3.110<small>,00</small>", page);
        Assert.DoesNotContain("style=", page);
    }

    [Fact]
    public async Task A_saving_that_is_corrected_to_a_reserve_is_under_the_emergencies_with_a_full_year()
    {
        var browser = await SignedIn();
        Sample();
        Balance(5000);
        var id = Budget.AddLine(
            new NewLine(BudgetView.Joint, "Wonen", "Repairs", null, LineKind.Saving,
                new AmountVersion(25, Rhythm.Monthly, null)), User);

        Budget.CorrectLine(id, BudgetView.Joint, LineKind.Reserve, User, null, Budget.Changes()[^1].Id);
        var page = await Get(browser);

        Assert.Matches($"regel={id}\">Repairs</a>[^\n]*\n[^\n]*\n<span class=\"n\">€ 300<small>,00</small></span>\n<span class=\"of\">full</span>", page);
    }

    [Fact]
    public async Task Too_little_money_says_how_much_is_short_and_still_names_each_part()
    {
        var browser = await SignedIn();
        Sample();
        Balance(1000);

        var page = await Get(browser);

        Assert.Contains("<span class=\"n short\">€ 890,00 short</span>", page);
        Assert.Equal(["bill", "reserve", "buffer", "rest"], Part().Matches(page).Select(match => match.Groups[1].Value));
    }

    [Fact]
    public async Task Each_bill_and_reserve_is_named_with_its_amounts_and_links_to_its_payments()
    {
        var browser = await SignedIn();
        var lines = Sample();
        Balance(5000);

        var page = await Get(browser);

        Assert.Contains($"<a href=\"/transacties?regel={lines["Insurance"]}\">Insurance</a> <small class=\"when\">March</small>", page);
        Assert.Contains("€ 500<small>,00</small></span>\n<span class=\"of\">of € 600</span>", page);
        Assert.Matches($"regel={lines["Health excess"]}\">Health excess</a>[^\n]*\n[^\n]*\n<span class=\"n\">€ 150<small>,00</small></span>\n<span class=\"of\">of € 385</span>", page);
        Assert.Matches("Pest control</a>[^\n]*\n[^\n]*\n<span class=\"n\">€ 200<small>,00</small></span>\n<span class=\"of\">full</span>", page);
        Assert.DoesNotContain("<details class=\"more\"", page);
        Assert.Contains("Coming up", page);
        Assert.Contains("around 24 February 2027", page);
    }

    [Fact]
    public async Task An_empty_reserve_is_shown_and_a_used_one_shows_the_date_and_the_payment()
    {
        var browser = await SignedIn();
        Account();
        var excess = Line("Health excess", LineKind.Reserve, 385);
        var pest = Line("Pest control", LineKind.Reserve, 200);
        Starts((excess, new(2026, 5, 1), 385), (pest, Today, 0));
        Pay(excess, new(2026, 5, 10), 385 + 90);

        var page = await Get(browser);

        Assert.Contains("Used on 10 May 2026: € 475,00, € 90,00 more than was reserved", page);
        Assert.Matches("Pest control</a>[^\n]*\n[^\n]*\n<span class=\"n\">€ 0<small>,00</small></span>", page);
    }

    [Fact]
    public async Task The_coming_year_shows_the_lowest_month_a_line_and_each_month()
    {
        var browser = await SignedIn();
        Account();
        var tax = Line("Local taxes", LineKind.Bill, 720);
        Pay(tax, new(2026, 2, 24), 720);
        Balance(5000);

        var page = await Get(browser);

        Assert.Contains("<p>Lowest: <strong>€ 4.400,00</strong> in February, after Local taxes</p>", page);
        Assert.Contains("<polyline", page);
        Assert.Contains("<summary>Each month</summary>", page);
        Assert.Contains($"<a href=\"/transacties?regel={tax}\">Local taxes € 720,00</a>", page);
        Assert.DoesNotContain("class=\"warning\"", page);
        Assert.DoesNotContain("style=", page);
    }

    [Fact]
    public async Task Three_bills_in_the_lowest_month_are_rows_behind_one_click()
    {
        var browser = await SignedIn();
        Account();
        var bills = new[] { ("Local taxes", 720m), ("Insurance", 600m), ("Water board", 480m) }
            .Select(bill => (Name: bill.Item1, Amount: bill.Item2, Line: Line(bill.Item1, LineKind.Bill, bill.Item2)))
            .ToList();
        foreach (var bill in bills)
            Pay(bill.Line, new(2026, 2, 20), bill.Amount);
        Balance(5000);

        var page = await Get(browser);

        Assert.Matches("<p>Lowest: <strong>€ [0-9.,]+</strong> in February</p>", page);
        Assert.Contains("<summary>After 3 bills</summary>", page);
        foreach (var (name, amount, line) in bills)
            Assert.Matches(
                $"<a href=\"/transacties\\?regel={line}\"><bdi>{name}</bdi></a></span><span class=\"n\">€ {amount:0},00</span>", page);
    }

    [Fact]
    public async Task Three_bills_without_a_known_month_are_counted_with_the_names_behind_one_click()
    {
        var browser = await SignedIn();
        Account();
        var bills = new[] { "Licence", "Permit", "Tax" }
            .Select(name => (Name: name, Line: Line(name, LineKind.Bill, 100)))
            .ToList();
        Balance(5000);

        var page = await Get(browser);

        Assert.Contains("No payment or month is known for 3 bills. They count in full. <a href=\"/instellingen\">Give the month</a>", page);
        Assert.Contains("<summary>3 bills</summary>", page);
        foreach (var (name, line) in bills)
            Assert.Contains($"<a href=\"/transacties?regel={line}\"><bdi>{name}</bdi></a>", page);
    }

    [Fact]
    public async Task A_year_that_does_not_fit_warns_with_the_month_the_bills_and_what_is_missing()
    {
        var browser = await SignedIn();
        Account();
        Pay(Line("Local taxes", LineKind.Bill, 720), new(2026, 2, 24), 720);
        Pay(Line("Insurance", LineKind.Bill, 600), new(2026, 2, 5), 600);
        Balance(1000);

        var page = await Get(browser);

        Assert.Contains("<h3>€ 350,00 is missing in February</h3>", page);
        Assert.Contains("<summary>Why: 2 bills in February</summary>", page);
        foreach (var (name, amount) in new[] { ("Local taxes", "€ 720,00"), ("Insurance", "€ 600,00") })
            Assert.Matches($"<bdi>{name}</bdi></a></span><span class=\"n\">{amount}</span>", page);
        Assert.Contains("<bdi>Balance then</bdi></span><span class=\"n\">-€ 100,00</span>", page);
        Assert.Contains("<bdi>Must stay</bdi></span><span class=\"n\">€ 250,00</span>", page);
    }

    [Fact]
    public async Task A_shortage_names_each_bill_without_a_known_month()
    {
        var browser = await SignedIn();
        Account();
        var licence = Line("Licence", LineKind.Bill, 130);
        var permit = Line("Permit", LineKind.Bill, 50);
        Balance(300);

        var page = await Get(browser);

        Assert.Contains("<summary>Why: 2 bills</summary>", page);
        Assert.Contains($"<a href=\"/transacties?regel={licence}\"><bdi>Licence</bdi></a> <small>month not known, in what must stay</small></span><span class=\"n\">€ 130,00</span>", page);
        Assert.Contains($"<a href=\"/transacties?regel={permit}\"><bdi>Permit</bdi></a> <small>month not known, in what must stay</small></span><span class=\"n\">€ 50,00</span>", page);
    }

    [Fact]
    public async Task Without_a_balance_there_is_no_coming_year()
    {
        var browser = await SignedIn();
        Sample();

        Assert.DoesNotContain("The next 12 months", await Get(browser));
    }

    [Fact]
    public async Task Only_the_five_largest_bills_are_open()
    {
        var browser = await SignedIn();
        Account();
        for (var number = 1; number <= 7; number++)
            Line($"Bill {number}", LineKind.Bill, number * 100);

        var page = await Get(browser);

        Assert.Contains("<summary>2 more bills, € 300,00</summary>", page);
        Assert.True(page.IndexOf("Bill 3</a>", StringComparison.Ordinal) < page.IndexOf("<summary>", StringComparison.Ordinal));
        Assert.True(page.IndexOf("Bill 2</a>", page.IndexOf("<summary>", StringComparison.Ordinal), StringComparison.Ordinal) > 0);
    }

    [Fact]
    public async Task Without_a_balance_the_page_asks_for_it_and_shows_what_must_stay()
    {
        var browser = await SignedIn();
        Sample();

        var page = await Get(browser);

        Assert.Contains("There is no balance yet. Type the balance of today", page);
        Assert.Contains("Must stay in this account: <strong>€ 1.890,00</strong>", page);
        Assert.Contains("action=\"/?handler=Balance\"", page);
        Assert.DoesNotContain("No purpose yet", page);
    }

    [Fact]
    public async Task A_typed_balance_is_saved_for_today_and_named_on_the_next_page()
    {
        var browser = await SignedIn();
        Sample();

        var saved = await Type(browser, "5.000,00");

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var page = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("Saved: a balance of € 5.000,00 on 30 December 2026.", page);
        Assert.Contains("Balance of 30 December 2026.", page);
        Assert.Equal((Today, 5000m), (Balances.Last(_account)!.Date, Balances.Last(_account)!.Amount));
    }

    [Theory]
    [InlineData("", "Type an amount.")]
    [InlineData("much", "This is not an amount. Type for example 1.234,50.")]
    public async Task A_balance_that_cannot_be_read_is_not_saved_and_the_page_says_why(string typed, string message)
    {
        var browser = await SignedIn();
        Sample();

        var response = await Type(browser, typed);

        Assert.Contains($"role=\"alert\">{message}</p>", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Null(Balances.Last(_account));
    }

    [Fact]
    public async Task An_expired_form_saves_nothing_and_says_so()
    {
        var browser = await SignedIn();
        Sample();

        var response = await browser.PostAsync("/?handler=Balance",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["balance"] = "10" }));

        Assert.Equal("/?fout=verlopen", response.Headers.Location!.OriginalString);
        Assert.Contains("The page had expired, so nothing is saved.", await Get(browser, "/?fout=verlopen"));
        Assert.Null(Balances.Last(_account));
    }

    [Fact]
    public async Task An_old_balance_and_open_questions_are_both_said_in_words()
    {
        var browser = await SignedIn();
        Sample();
        Balance(5000, Today.AddDays(-15));
        for (var number = 1; number <= 3; number++)
            Import(Today.AddDays(-20), 10, $"NL00TEST000000010{number}");

        var page = await Get(browser);

        Assert.Contains("The balance is 15 days old.", page);
        Assert.Contains("3 questions about payments are open.", page);
    }

    [Fact]
    public async Task Later_payments_late_unknown_and_unsaid_parts_are_said_with_their_links()
    {
        var browser = await SignedIn();
        Account();
        var insurance = Line("Insurance", LineKind.Bill, 600);
        var tax = Line("Tax", LineKind.Bill, 300);
        Line("Pest control", LineKind.Reserve, 200);
        Pay(insurance, new(2025, 11, 1), 600);
        Balance(5000, Today.AddDays(-2));
        Import(Today.AddDays(-1), 10);

        var page = await Get(browser);

        Assert.Contains($"<a href=\"/transacties?rekening={_account}&van=2026-12-29\">1 payment is dated after the balance</a> of 28 December 2026, so the balance does not count it.", page);
        Assert.Contains($"<a href=\"/transacties?regel={insurance}\">Insurance</a> is late: it was expected around 1 November 2026. It counts in full.", page);
        Assert.Contains($"No payment or month is known for <a href=\"/transacties?regel={tax}\">Tax</a>. It counts in full. <a href=\"/instellingen\">Give the month</a>", page);
        Assert.Contains("<h3>What is already set aside for Pest control?</h3>", page);
        Assert.Contains("It counts as full before the first payment.", page);
        Assert.Contains("<a class=\"button plain\" href=\"/instellingen\">Fill in</a>", page);
    }

    [Fact]
    public async Task A_bill_more_than_a_year_away_is_named_with_its_year()
    {
        var browser = await SignedIn();
        Account();
        Pay(Line("Passport", LineKind.Bill, 80, Rhythm.EveryMonths(24)), new(2026, 3, 15), 80);

        var page = await Get(browser);

        Assert.Contains("Passport</a> <small class=\"when\">March 2028</small>", page);
    }

    private Dictionary<string, long> Sample()
    {
        Account();
        var lines = new Dictionary<string, long>
        {
            ["Insurance"] = Line("Insurance", LineKind.Bill, 600),
            ["Local taxes"] = Line("Local taxes", LineKind.Bill, 720),
            ["Water"] = Line("Water", LineKind.Bill, 120, Rhythm.EveryMonths(3)),
            ["Health excess"] = Line("Health excess", LineKind.Reserve, 385),
            ["Pest control"] = Line("Pest control", LineKind.Reserve, 200),
            ["Repairs"] = Line("Repairs", LineKind.Reserve, 600),
        };
        Pay(lines["Insurance"], new(2026, 3, 15), 600);
        Pay(lines["Local taxes"], new(2026, 2, 24), 720);
        Pay(lines["Water"], new(2026, 11, 10), 120);
        Starts((lines["Health excess"], Today, 150), (lines["Pest control"], Today, 200), (lines["Repairs"], Today, 50));
        return lines;
    }

    private void Account() => _account = Transactions.AddAccount(Number, "Bills account", AccountKind.Bills, "joint");

    private long Line(string name, LineKind kind, decimal amount, Rhythm? rhythm = null) => Budget.AddLine(
        new NewLine("joint", "Home", name, null, kind, new AmountVersion(amount, rhythm ?? Rhythm.Yearly, null)), User);

    private void Starts(params (long Line, DateOnly Date, decimal Amount)[] starts) => Balances.Save(
        new PotSettings(250, starts.ToDictionary(start => start.Line, start => new ReserveStart(start.Date, start.Amount)),
            new Dictionary<long, int?>()), Balances.Revision);

    private void Balance(decimal amount, DateOnly? date = null) =>
        Balances.Add(new Balance(_account, date ?? Today, amount, User));

    private long Import(DateOnly date, decimal amount, string counter = "NL00TEST0000000001") => Transactions.Import(
        [new BankTransaction(Number, $"ref-{++_reference}", date, -amount, counter, "Sample shop", "Transfer", "Sample", null, null)],
        "knab.csv", User).Added.Single().Id;

    private void Pay(long line, DateOnly date, decimal amount) => Transactions.Place(
        Import(date, amount), new Placement.OnLines([(line, -amount)]), new PlacedBy.Person(User));

    private static Task<HttpResponseMessage> Type(HttpClient browser, string balance) =>
        TemporaryHost.Submit(browser, "/", "/?handler=Balance", ("balance", balance));

    private static async Task<string> Get(HttpClient browser, string path = "/") =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path)).ReplaceLineEndings("\n");

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        return browser;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset? Fixed { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }

    [GeneratedRegex("<h2 class=\"kind (\\w+)")]
    private static partial Regex Part();
}
