using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class TimelinePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/tijdlijn";
    private const string Joint = "NL00TEST0123456789";
    private const string Holiday = "1000009";
    private const string User = "aad:test:sam";

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();
    private int _reference;
    private long _joint;
    private long _holiday;

    public TimelinePageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task A_payment_shows_its_budget_line_or_asks_for_it()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var placed = Add(Joint, "2026-12-01", -30m, "Voorbeeld Water");
        Store.Place(placed, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));
        var open = Add(Joint, "2026-12-02", -12m, "Voorbeeld Shop");

        var page = await Get(browser, Page);

        Assert.Matches($"id=\"r{placed}\"[^>]*>.*?Voorbeeld Water.*?€ 30<small>,00</small>.*?Water</i>", page);
        Assert.Matches($"class=\"ev ask\" id=\"r{open}\" href=\"/transacties/anders/{open}\\?terug=%2Ftransacties%2Ftijdlijn\"", page);
        Assert.Contains("What was this for?", page);
        Assert.Contains("Unknown <b>1</b>", page);
    }

    [Fact]
    public async Task An_unplaced_payment_to_an_own_account_asks_its_question_and_is_counted()
    {
        var browser = await SignedIn();
        var sent = Add(Joint, "2026-12-01", -250m, "Holiday", Holiday);
        var received = Add(Holiday, "2026-12-01", 250m, "Joint", Joint);
        Move(received, _joint);
        var alone = Add(Joint, "2026-12-02", -40m, "Holiday", Holiday);

        var page = await Get(browser, Page);
        var unknown = await Get(browser, $"{Page}?toon=te-doen");

        foreach (var view in new[] { page, unknown })
        {
            Assert.Contains($"class=\"ev ask\" id=\"r{sent}\"", view);
            Assert.Contains($"class=\"ev ask\" id=\"r{alone}\"", view);
            Assert.Contains("Unknown <b>2</b>", view);
        }

        Assert.Single(Regex.Matches(page, "class=\"ev mv"));
        Assert.DoesNotContain("class=\"ev mv", unknown);
    }

    [Theory]
    [InlineData(20, "What was this for?</u>", 20)]
    [InlineData(21, "?</u>", 21)]
    public async Task With_more_than_20_unknown_payments_the_question_is_said_once(int unknown, string mark, int marks)
    {
        var browser = await SignedIn();
        for (var index = 0; index < unknown; index++)
            Add(Joint, "2026-12-01", -12m, $"Voorbeeld Shop {index}");

        var page = await Get(browser, Page);

        Assert.Equal(marks, Regex.Matches(page, Regex.Escape($"<u>{mark}")).Count);
        Assert.Equal(unknown > 20, page.Contains("Choose a payment with this mark to answer."));
    }

    [Fact]
    public async Task A_move_in_both_statements_is_one_line_and_each_row_of_the_list_is_there_once()
    {
        var browser = await SignedIn();
        var sent = Add(Joint, "2026-12-01", -250m, "Holiday", Holiday);
        var received = Add(Holiday, "2026-12-03", 250m, "Joint", Joint);
        var shop = Add(Joint, "2026-12-02", -12m, "Voorbeeld Shop");
        Move(sent, _holiday);
        Move(received, _joint);

        var page = await Get(browser, Page);
        var between = await Get(browser, $"{Page}?toon=eigen");

        Assert.Single(Regex.Matches(page, "<g class=\"tr p0\"><title>From Joint to Holiday, 3 December 2026, € 250,00</title>")
            .Select(match => match.Value).Distinct());
        Assert.Single(Regex.Matches(page, "class=\"ev mv"));
        Assert.DoesNotContain($"id=\"r{received}\"", page);
        Assert.Contains($"id=\"r{shop}\"", page);
        Assert.DoesNotContain($"id=\"r{shop}\"", between);
        Assert.Contains($"id=\"r{sent}\"", between);

        var opened = await Get(browser, $"{Page}?open={sent}");
        Assert.Equal(2, Regex.Matches(opened, "<div class=\"txmore\">").Count);
    }

    [Fact]
    public async Task A_click_on_a_payment_opens_the_details_of_the_list()
    {
        var browser = await SignedIn();
        var paid = Add(Joint, "2026-12-01", -30m, "Voorbeeld Water");
        Store.Place(paid, new Placement.OnLines([(AddLine("Water"), -30m)]), new PlacedBy.Person(User));

        var page = await Get(browser, $"{Page}?open={paid}");

        Assert.Contains("What the bank says", page);
        Assert.Contains($"href=\"/transacties/anders/{paid}?terug=%2Ftransacties%2Ftijdlijn\">Change the budget line</a>", page);
    }

    [Fact]
    public async Task An_answer_with_a_rule_colours_the_other_payments_too_and_can_be_undone()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var payments = Enumerable.Range(1, 4).Select(day => Add(Joint, $"2026-12-0{day}", -30m, "Voorbeeld Water")).ToList();
        var back = $"{Page}";

        var saved = await Answer(browser, payments[3], back, ("Pick", $"{water}"), ("Always", "true"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var location = saved.Headers.Location!.ToString();
        Assert.StartsWith($"{Page}?melding=", location);
        Assert.EndsWith($"&rij={payments[3]}", location);
        var after = await Get(browser, location);
        Assert.Contains("Also placed now: 3 payments.", after);
        Assert.DoesNotContain("What was this for?", after);
        Assert.Contains("Unknown <b>0</b>", after);
        var undo = WebUtility.HtmlDecode(Regex.Match(after, "action=\"([^\"]*handler=Undo[^\"]*)\"").Groups[1].Value);

        var undone = await TemporaryHost.Submit(browser, location, undo);

        Assert.Contains("rij=", undone.Headers.Location!.ToString());
        var restored = await Get(browser, undone.Headers.Location!.ToString());
        Assert.Contains("Undone", restored);
        Assert.Contains("Unknown <b>4</b>", restored);
    }

    [Fact]
    public async Task An_answer_that_somebody_else_gave_first_is_refused_on_the_timeline()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Sewer");
        var paid = Add(Joint, "2026-12-01", -30m, "Voorbeeld Water");
        var form = $"/transacties/anders/{paid}?terug={Uri.EscapeDataString(Page)}";
        var html = await browser.GetStringAsync(form);
        var seen = Regex.Match(html, "name=\"seen\" value=\"([^\"]*)\"").Groups[1].Value;
        Store.Place(paid, new Placement.OnLines([(sewer, -30m)]), new PlacedBy.Person(User));

        var refused = await TemporaryHost.Submit(browser, form, form, ("seen", seen), ("terug", Page), ("Pick", $"{water}"));

        var page = await Get(browser, refused.Headers.Location!.ToString());
        Assert.StartsWith(Page, refused.Headers.Location!.ToString());
        Assert.Contains("answered in the meantime, so nothing is saved", page);
        Assert.Equal(sewer, Assert.Single(Store.Payments().Single().Parts).LineId);
    }

    [Fact]
    public async Task An_account_that_is_left_out_is_remembered_and_said()
    {
        var browser = await SignedIn();
        Add(Joint, "2026-12-01", -12m, "Voorbeeld Shop");
        Add(Holiday, "2026-12-02", -20m, "Voorbeeld Camping");

        await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Accounts", ("shown", $"{_joint}"), ("terug", Page));
        var page = await Get(browser, Page);

        Assert.DoesNotContain("Voorbeeld Camping", page);
        Assert.Contains("1 payment of accounts that you left out, not shown here.", page);
        Assert.Contains("<input type=\"checkbox\" name=\"shown\" value=\"" + _holiday + "\">", page);
    }

    [Fact]
    public async Task Leaving_out_every_account_is_refused()
    {
        var browser = await SignedIn();
        Add(Joint, "2026-12-01", -12m, "Voorbeeld Shop");

        var refused = await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Accounts", ("terug", Page));
        var page = await Get(browser, refused.Headers.Location!.ToString());

        Assert.Contains("Choose at least one account. Nothing is changed.", page);
        Assert.Contains("Voorbeeld Shop", page);
    }

    [Fact]
    public async Task The_balance_of_a_month_is_that_of_the_accounts_page_and_is_not_guessed()
    {
        var browser = await SignedIn();
        Add(Joint, "2026-11-01", -100m, "Voorbeeld Shop");
        Add(Joint, "2026-12-01", -40m, "Voorbeeld Shop");
        var balances = _host.Services.GetRequiredService<BalanceStore>();
        balances.Add(new Balance(_joint, new DateOnly(2026, 12, 15), 1000m, User));

        var page = await Get(browser, Page);
        var accounts = await Get(browser, "/rekeningen");

        var months = Regex.Matches(page, "<div class=\"tlmon\">.*?</div>").Select(match => match.Value).ToList();
        Assert.Contains("€ 1.000", months[0]);
        Assert.Contains("€ 1.040", months[1]);
        Assert.Contains("1.000<small>,00</small>", accounts);
        Assert.All(months, month => Assert.Contains($"class=\"cell narrow none\" data-account=\"{_holiday}\"", month));
    }

    [Fact]
    public async Task A_budget_with_one_account_has_one_line()
    {
        var browser = await SignedIn(holiday: false);
        Add(Joint, "2026-12-01", -12m, "Voorbeeld Shop");

        var page = await Get(browser, Page);

        Assert.Single(Regex.Matches(Regex.Match(page, "<svg class=\"tllanes d\".*?</svg>").Value, "<line "));
    }

    [Fact]
    public async Task Older_months_come_with_Show_earlier_and_the_search_of_the_list_works()
    {
        var browser = await SignedIn();
        Add(Joint, "2026-09-01", -1m, "Voorbeeld September");
        Add(Joint, "2026-11-01", -2m, "Voorbeeld November");
        Add(Joint, "2026-12-01", -3m, "Voorbeeld December");

        var page = await Get(browser, Page);
        var earlier = await Get(browser, $"{Page}?maanden=4");
        var found = await Get(browser, $"{Page}?zoek=September");
        var unknown = await Get(browser, $"{Page}?toon=te-doen");
        var list = await Get(browser, "/transacties?zoek=September");

        Assert.DoesNotContain("Voorbeeld September", page);
        Assert.Contains("Show earlier</a>", page);
        Assert.Contains("Voorbeeld September", earlier);
        Assert.Contains("Voorbeeld September", found);
        Assert.DoesNotContain("Voorbeeld December", found);
        Assert.Contains("Voorbeeld September", unknown);
        Assert.Contains("href=\"/transacties/tijdlijn?zoek=September\">Timeline</a>", list);
    }

    [Fact]
    public async Task Show_earlier_goes_further_back_than_the_months_that_a_wanted_payment_brought()
    {
        var browser = await SignedIn();
        var payments = Enumerable.Range(5, 8)
            .Select(month => Add(Joint, $"2026-{month:00}-01", -1m, $"Voorbeeld {month}")).ToList();

        var page = await Get(browser, $"{Page}?rij={payments[2]}");

        Assert.Contains("Voorbeeld 7", page);
        Assert.DoesNotContain("Voorbeeld 6", page);
        Assert.Matches($"href=\"{Page}\\?maanden=8#r{payments[2]}\">Show earlier</a>", page);
    }

    [Fact]
    public async Task A_move_from_a_left_out_account_opens_the_received_payment()
    {
        var browser = await SignedIn();
        var sent = Add(Joint, "2026-12-01", -250m, "Sent to holiday", Holiday);
        var received = Add(Holiday, "2026-12-01", 250m, "Got from joint", Joint);
        Move(sent, _holiday);
        Move(received, _joint);
        await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Accounts", ("shown", $"{_holiday}"), ("terug", Page));

        var page = await Get(browser, Page);
        var opened = await Get(browser, $"{Page}?open={received}");

        Assert.Matches($"id=\"r{received}\"[^>]*>.*?Got from joint", page);
        Assert.DoesNotContain("Sent to holiday", page);
        Assert.Single(Regex.Matches(opened, "<div class=\"txmore\">"));
        Assert.Contains($"/transacties/anders/{received}?", opened);
    }

    [Fact]
    public async Task Each_anchor_is_there_once_and_Show_earlier_and_the_way_back_find_a_move()
    {
        var browser = await SignedIn();
        const string Buffer = "1000010";
        var buffer = Store.AddAccount(Buffer, "Buffer", AccountKind.Pot, "joint");
        Move(Add(Joint, "2026-12-02", -20m, "Buffer", Buffer), buffer);
        Move(Add(Joint, "2026-12-02", -30m, "Holiday", Holiday), _holiday);
        var sent = Add(Joint, "2026-11-02", -250m, "Holiday", Holiday);
        var received = Add(Holiday, "2026-11-02", 250m, "Joint", Joint);
        Move(sent, _holiday);
        Move(received, _joint);
        Add(Joint, "2026-09-01", -1m, "Voorbeeld September");

        var page = await Get(browser, $"{Page}?rij={received}");

        var anchors = Regex.Matches(page, "id=\"(r\\d+)\"").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(anchors.Distinct(), anchors);
        Assert.DoesNotContain(" style=\"", page);
        Assert.Contains("<div class=\"ev mv\" tabindex=\"0\">", page);
        Assert.Matches($"id=\"r{sent}\"[^>]* autofocus", page);
        var earlier = Regex.Match(page, "href=\"[^\"]*#(r\\d+)\">Show earlier</a>").Groups[1].Value;
        Assert.Contains(earlier, anchors);
    }

    [Fact]
    public async Task With_a_budget_line_chosen_the_timeline_shows_its_payments_and_the_same_balances()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        foreach (var day in new[] { 1, 2 })
            Store.Place(Add(Joint, $"2026-12-0{day}", -30m, "Voorbeeld Water"),
                new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));
        Add(Joint, "2026-12-03", -12m, "Voorbeeld Shop");
        _host.Services.GetRequiredService<BalanceStore>().Add(new Balance(_joint, new DateOnly(2026, 12, 15), 1000m, User));

        var page = await Get(browser, $"{Page}?regel={water}");

        Assert.Equal(2, Regex.Matches(page, "<a class=\"ev\" ").Count);
        Assert.DoesNotContain("Voorbeeld Shop", page);
        Assert.Contains("€ 1.000", Regex.Match(page, "<div class=\"tlmon\">.*?</div>").Value);
    }

    private long AddLine(string name) => Budget.AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(30m, Rhythm.Monthly, null)), User);

    private long Add(string account, string date, decimal amount, string name, string counter = "NL00TEST0000000001")
    {
        var reference = $"T{++_reference}";
        Store.Import(
            [new BankTransaction(account, reference, DateOnly.Parse(date), amount, counter, name, "Overboeking", name, null, null)],
            $"{reference}.csv", User);
        return Store.Payments().Single(payment => payment.Transaction.Reference == reference).Id;
    }

    private void Move(long id, long to) => Store.Place(id, new Placement.Transfer(to), new PlacedBy.OwnAccount());

    private async Task<HttpResponseMessage> Answer(
        HttpClient browser, long id, string back, params (string Name, string Value)[] fields)
    {
        var form = $"/transacties/anders/{id}?terug={Uri.EscapeDataString(back)}";
        var html = await browser.GetStringAsync(form);
        var seen = Regex.Match(html, "name=\"seen\" value=\"([^\"]*)\"").Groups[1].Value;
        return await TemporaryHost.Submit(browser, form, form, [("seen", seen), ("terug", back), .. fields]);
    }

    private static async Task<string> Get(HttpClient browser, string page) =>
        Spaces().Replace(WebUtility.HtmlDecode(await browser.GetStringAsync(page)), " ");

    private async Task<HttpClient> SignedIn(bool holiday = true)
    {
        _joint = Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        if (holiday)
            _holiday = Store.AddAccount(Holiday, "Holiday", AccountKind.Pot, "joint");
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        return browser;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
