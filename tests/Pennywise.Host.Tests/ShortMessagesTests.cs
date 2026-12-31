using System.Net;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class ShortMessagesTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Bills = "NL00TEST0123456789";
    private const string Joint = "NL00TEST0000000009";
    private const string Kim = "NL00TEST0000000001";
    private const string Sam = "NL00TEST0000000002";

    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly DateOnly January = new(2027, 1, 1);

    private readonly TemporaryHost _host = new();
    private readonly Clock _clock = new();
    private readonly List<long> _lines = [];
    private int _reference;

    public ShortMessagesTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task Every_page_of_a_full_household_has_short_messages()
    {
        var browser = await SignedIn();
        var scenario = Household();
        var payment = Transactions.Payments()[0].Id;
        var ids = new Dictionary<string, long> { ["Budget"] = _lines[0], ["Scenarios"] = scenario, ["Transactions"] = payment };

        var routes = _host.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .Select(action => action.AttributeRouteInfo!.Template!)
            .Distinct()
            .ToList();
        Assert.Contains("budget/inleg", routes);
        foreach (var route in routes)
        {
            var path = route.Replace("{id:long}", $"{ids.GetValueOrDefault(route.Split('/')[0] switch
            {
                "budget" => "Budget",
                "scenarios" => "Scenarios",
                _ => "Transactions",
            })}").Replace("{id:long?}", "");
            var response = await browser.GetAsync($"/{path}");
            var expected = route == "transacties/naam" ? HttpStatusCode.Redirect : HttpStatusCode.OK;
            Assert.True(response.StatusCode == expected, $"{path}: {response.StatusCode}");
        }

        var start = await Get(browser, "/");
        Assert.Contains("What is already set aside for 6 reserves?", start);
        Assert.Contains("more message", start);
        foreach (var number in Enumerable.Range(1, 6))
            Assert.Contains($"<bdi>Reserve number {number}</bdi>", start);
        foreach (var name in new[] { "Car insurance", "Water board charges", "Home insurance" })
            Assert.Contains(name, start);
        Assert.Contains("The deposit goes up from 1 January", start);
        Assert.Contains("Why: 5 bills<", start);
        Assert.Contains("href=\"/budget/inleg\">See the deposits</a>", start);
        var deposit = await Get(browser, "/budget/inleg");
        Assert.Contains("standing order", deposit);
        Assert.DoesNotContain("See the deposits", deposit);
    }

    [Fact]
    public async Task What_is_wrong_comes_before_questions_and_news_on_the_start_page()
    {
        var browser = await SignedIn();
        Household();
        _host.Services.GetRequiredService<AccessRequests>().Refused(new CurrentUser("sample", "Robin Voorbeeld"));

        var start = await Get(browser, "/");

        var order = new[]
        {
            "2 deposits are not received yet",
            "What is already set aside for 6 reserves?",
            "more messages</summary>",
            "Somebody is waiting for access",
            "The deposit goes up from 1 January",
        }.Select(text => start.IndexOf(text, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public async Task A_move_with_its_reasons_is_never_folded_under_more_messages()
    {
        var browser = await SignedIn();
        Household();
        _host.Services.GetRequiredService<AccessRequests>().Refused(new CurrentUser("sample", "Robin Voorbeeld"));
        var joint = Transactions.Accounts().Single(account => account.Kind == AccountKind.Joint).Id;
        _host.Services.GetRequiredService<BalanceStore>().Add(new Balance(joint, Today, 5000, User));

        var start = await Get(browser, "/");

        var fold = start.IndexOf("<details class=\"more-messages\">", StringComparison.Ordinal);
        var move = start.IndexOf("<h3>Can go to Bills account:", StringComparison.Ordinal);
        Assert.InRange(move, 0, fold);
        Assert.Contains("<summary>4 more messages</summary>", start);
    }

    [Fact]
    public async Task The_rules_for_messages_apply_to_every_screen_width()
    {
        var css = await _host.CreateBrowser().GetStringAsync("/app.css");

        var before = css[..css.IndexOf("/* Messages:", StringComparison.Ordinal)];

        Assert.Equal(before.Count(character => character == '{'), before.Count(character => character == '}'));
        Assert.Equal(css.Count(character => character == '{'), css.Count(character => character == '}'));
    }

    [Fact]
    public async Task Changes_for_two_persons_and_an_update_of_all_amounts_are_said_in_rows()
    {
        var browser = await SignedIn();
        Household();
        var fields = Budget.Lines()
            .SelectMany(line => new[]
            {
                ($"a{line.Id}", "777"),
                ($"w{line.Id}", Pages.Budget.UpdateModel.Was(line.On(January)!)),
            })
            .Prepend(("Seen", $"{Budget.Changes().Max(change => change.Id)}"))
            .Append(("From", "2027-01-01"))
            .Append(("Shown", "2027-01-01"))
            .ToArray();

        var saved = await TemporaryHost.Submit(browser, "/budget/bijwerken", "/budget/bijwerken?handler=Save", fields);
        var page = await Get(browser, saved.Headers.Location!.ToString());

        Assert.Contains($"Saved: {Budget.Lines().Count} amounts from 1 January 2027", page);
        Assert.Contains("<bdi>Kim</bdi>", page);
        Assert.Contains("<bdi>Sam</bdi>", page);
    }

    [Fact]
    public void A_long_message_behind_more_messages_is_found()
    {
        const string shown = "<p class=\"notice\">A</p><p class=\"warning\">B</p><div class=\"saved\">C</div>";

        Assert.Empty(ShortMessages.Problems(
            $"{shown}<details class=\"more-messages\"><summary>1 more message</summary><p class=\"news\">D</p></details>"));
        Assert.StartsWith("3 sentences", Assert.Single(ShortMessages.Problems(
            $"{shown}<details class=\"more-messages\"><summary>1 more message</summary><section class=\"news\"><p>One. Two. Three.</p></section></details>")));
    }

    [Theory]
    [InlineData("<p class=\"notice\">Water costs € 1,00 and gas costs € 2,00.</p>", "More than one amount")]
    [InlineData("<section class=\"news\"><p>One. Two. Three.</p></section>", "3 sentences")]
    [InlineData("<p class=\"notice\">A</p><p class=\"warning\">B</p><div class=\"saved\">C</div><div class=\"news\">D</div>", "4 messages")]
    [InlineData("<div class=\"saved stays\"><details open><summary>Why</summary><p>€ 1,00 and € 2,00</p></details></div>", "More than one amount")]
    public void A_long_message_is_found(string html, string problem) =>
        Assert.StartsWith(problem, Assert.Single(ShortMessages.Problems(html)));

    [Theory]
    [InlineData("<div role=\"status\"><p>One. Two. Three.</p></div>")]
    [InlineData("<p role=\"alert\">One. Two. Three.</p>")]
    public void A_long_message_with_only_a_role_is_found(string html) =>
        Assert.StartsWith("3 sentences", Assert.Single(ShortMessages.Problems(html)));

    [Fact]
    public void A_sentence_over_120_characters_is_found() => Assert.StartsWith(
        "A sentence of 121 characters",
        Assert.Single(ShortMessages.Problems($"<p class=\"warning\">{new string('a', 120)}.</p>")));

    [Theory]
    [InlineData("<p class=\"saved\"><s>€ 385<small>,00</small></s> → <strong>€ 400<small>,00</small></strong> per year</p>")]
    [InlineData("<div class=\"news\"><details><summary>Why</summary><p>€ 1,00 and € 2,00. Two. Three.</p></details></div>")]
    [InlineData("<div class=\"news\"><div class=\"r\"><span>€ 1,00</span><span>€ 2,00</span></div></div>")]
    [InlineData("<p>€ 1,00 and € 2,00. Two. Three.</p>")]
    public void A_short_message_passes(string html) => Assert.Empty(ShortMessages.Problems(html));

    private long Household()
    {
        var bills = Transactions.AddAccount(Bills, "Bills account", AccountKind.Bills, "joint");
        Transactions.AddAccount(Joint, "Joint account", AccountKind.Joint, "joint");
        _host.Services.GetRequiredService<BalanceStore>().Add(new Balance(bills, Today, 100, User));
        Budget.AddIncome(new Income("Kim", 3000, null), User);
        Budget.AddIncome(new Income("Sam", 2000, null), User);
        foreach (var number in Enumerable.Range(1, 6))
            Line("joint", $"Reserve number {number}", LineKind.Reserve, 300);
        foreach (var name in new[] { "Car insurance", "Water board charges", "Home insurance" })
            Pay(Line("joint", name, LineKind.Bill, 900), new(2026, 2, 3), 900, bills);
        foreach (var person in new[] { "Kim", "Sam" })
        {
            var health = Line(person, "Health insurance", LineKind.Bill, 1800, through: true);
            Budget.ChangeAmount(health, new AmountVersion(2400, Rhythm.Yearly, January), null, User);
            foreach (var month in new[] { 9, 10, 11 })
                Deposit(person, person == "Kim" ? Kim : Sam, new(2026, month, 1));
        }

        Transactions.Import(
            [new BankTransaction(Bills, $"ref-{++_reference}", Today, -12, "NL00TEST0000000003", "Sample shop", "Transfer", "Sample", null, null)],
            "knab.csv", User);
        return _host.Services.GetRequiredService<ScenarioStore>().Add("Less work", January, User);
    }

    private long Line(string owner, string name, LineKind kind, decimal amount, bool through = false)
    {
        var id = Budget.AddLine(new NewLine(owner, "Home", name, null, kind,
            new AmountVersion(amount, Rhythm.Yearly, null), through), User);
        _lines.Add(id);
        return id;
    }

    private void Pay(long line, DateOnly date, decimal amount, long account) => Transactions.Place(
        Transactions.Import(
            [new BankTransaction(Bills, $"ref-{++_reference}", date, -amount, "NL00TEST0000000003", "Sample shop", "Transfer", "Sample", null, null)],
            "knab.csv", User).Added.Single().Id,
        new Placement.OnLines([(line, -amount)]), new PlacedBy.Person(User));

    private void Deposit(string person, string number, DateOnly month) => Transactions.Place(
        Transactions.Import(
            [new BankTransaction(Joint, $"ref-{++_reference}", month, 500, number, $"{person} Voorbeeld", "Transfer", "", null, null)],
            "knab.csv", User).Added.Single().Id,
        new Placement.Deposit(person, month), new PlacedBy.Person(User));

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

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
}
