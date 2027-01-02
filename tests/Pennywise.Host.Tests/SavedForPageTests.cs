using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class SavedForPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private static readonly DateOnly Today = new(2026, 12, 15);

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();

    public SavedForPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task A_personal_budget_shows_what_is_full_what_is_extra_and_when_there_is_enough()
    {
        var browser = await SignedIn();
        There(Add("Shoes", LineKind.Reserve, 120m, 12), 120m);
        There(Add("Shirts", LineKind.Keep, 15m, 3), 82.50m);
        There(Add("Bicycle", LineKind.Reserve, 900m, 72), 520m);

        var page = await Page(browser, "/budget?van=Sam");

        Assert.Contains("Enough, saving stops", page);
        Assert.Contains("<span class=\"extra\">€ 22,50 extra</span>", page);
        Assert.Contains("Enough in July 2029", page);
        Assert.Contains("€ 10,00 less per month now: Shoes has enough and stops saving.", page);
    }

    [Fact]
    public async Task A_line_below_zero_says_that_it_comes_from_the_next_months()
    {
        var browser = await SignedIn();
        var line = Add("Fuel", LineKind.Keep, 45m, 1);
        There(line, 0m);
        Transactions.AddAccount("NL00TEST0123456789", "Sam's account", AccountKind.Personal, "Sam");
        var payment = Transactions.Import([new BankTransaction("NL00TEST0123456789", "1", Today, -32.40m, "", "Station", "", "",
            null, null)], "sam.csv", User).Added.Single();
        Transactions.Place(payment.Id, new Placement.OnLines([(line, -32.40m)]), new PlacedBy.Person(User));

        var page = await Page(browser, "/budget?van=Sam");

        Assert.Contains("Comes from the next months", page);
        Assert.Contains("− € 32,40", page);
        Assert.DoesNotContain("more than was reserved", page);
    }

    [Fact]
    public async Task The_account_with_the_money_is_compared_with_what_should_be_there()
    {
        var browser = await SignedIn();
        There(Add("Coat", LineKind.Reserve, 360m, 48), 210m);
        var without = await Page(browser, "/budget?van=Sam");
        var account = Transactions.AddAccount("NL00TEST0123456789", "Sam's account", AccountKind.Personal, "Sam");

        var chosen = await Page(browser, (await Choose(browser, $"{account}")).Headers.Location!.OriginalString);
        Balances.Add(new Balance(account, Today, 200m, User));
        var compared = await Page(browser, "/budget?van=Sam");

        Assert.Contains("Import a statement of an account of Sam first", without);
        Assert.Contains("Type the balance of Sam's account", chosen);
        Assert.Contains("Should be there: <strong>€ 210,00</strong>", compared);
        Assert.Contains("€ 10,00 less than should be there.", compared);
    }

    [Fact]
    public async Task An_account_of_somebody_else_cannot_be_chosen()
    {
        var browser = await SignedIn();
        There(Add("Coat", LineKind.Reserve, 360m, 48), 210m);
        var account = Transactions.AddAccount("NL00TEST0123456789", "Joint account", AccountKind.Joint, "joint");

        var page = await Read(await Choose(browser, $"{account}"));

        Assert.Contains("Choose an account from the list. Nothing is saved.", page);
        Assert.Null(Balances.SavedIn("Sam"));
    }

    [Fact]
    public async Task The_lines_of_an_older_version_are_asked_once_with_keep_saving_filled_in()
    {
        var browser = await SignedIn();
        var fuel = Add("Fuel", LineKind.Bill, 45m, 1);
        var coat = Add("Coat", LineKind.Reserve, 360m, 48);
        var phone = Add("Phone", LineKind.Bill, 22m, 1);
        Waits(fuel, coat, phone);
        var asked = await Page(browser, "/budget?van=Sam");

        var saved = await Answer(browser, (fuel, "Keep", ""), (coat, "Reserve", "210,00"), (phone, "Bill", ""));

        Assert.Contains("<option value=\"Keep\" selected=\"selected\">Keep saving</option>", asked);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([LineKind.Keep, LineKind.Reserve, LineKind.Bill], Budget.Lines().Select(line => line.Kind));
        Assert.Equal((0m, 210m), (Balances.ReserveStarts()[fuel].Amount, Balances.ReserveStarts()[coat].Amount));
        Assert.False(Balances.ReserveStarts().ContainsKey(phone));
        Assert.DoesNotContain("id=\"asked\"", await Page(browser, "/budget?van=Sam"));
    }

    [Theory]
    [InlineData("Keep", "much", "This is not an amount.")]
    [InlineData("Keep", "-5", "An amount cannot be below zero.")]
    [InlineData("Reserve", "400", "This is more than the amount. Enter at most € 360,00.")]
    [InlineData("Gift", "0", "Choose an answer from the list.")]
    public async Task A_wrong_answer_is_said_at_its_line_and_nothing_is_saved(string kind, string there, string said)
    {
        var browser = await SignedIn();
        var coat = Add("Coat", LineKind.Reserve, 360m, 48);
        Waits(coat);

        var page = await Read(await Answer(browser, (coat, kind, there)));

        Assert.Contains("Nothing is saved.", page);
        Assert.Contains($"<span class=\"error\">{said}", page);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Contains(coat, Budget.ToAsk());
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("82,50", 82.50)]
    public async Task A_new_line_that_saves_starts_with_what_is_typed_and_empty_is_nothing(string typed, double there)
    {
        var browser = await SignedIn();

        await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel", ("Name", "Shirts"), ("Group", "Looks"),
            ("Amount", "15"), ("Every", "3"), ("Unit", "months"), ("From", "2027-01-01"), ("Kind", "Keep"),
            ("Owner", "joint"), ("There", typed), ("Seen", "0"));

        Assert.Equal((decimal)there, Balances.ReserveStarts()[Budget.Lines().Single().Id].Amount);
    }

    [Theory]
    [InlineData(LineKind.Reserve, "Keep", 210)]
    [InlineData(LineKind.Keep, "Reserve", 210)]
    [InlineData(LineKind.Bill, "Keep", 0)]
    public async Task Another_answer_on_the_page_of_a_line_keeps_what_is_there(LineKind kind, string answer, int there)
    {
        var browser = await SignedIn();
        var line = Add("Coat", kind, 360m, 48);
        if (kind != LineKind.Bill)
            There(line, 210m);

        var seen = Budget.Changes().Max(change => change.Id);
        await TemporaryHost.Submit(browser, $"/budget/regel/{line}", $"/budget/regel/{line}?handler=Correct",
            ("Kind", answer), ("Owner", "Sam"), ("Seen", $"{seen}"));

        Assert.Equal(there, Balances.ReserveStarts()[line].Amount);
    }

    [Fact]
    public async Task A_reserve_that_was_used_this_month_is_not_said_to_have_enough()
    {
        var browser = await SignedIn();
        var line = Add("Shoes", LineKind.Reserve, 120m, 12);
        Balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart> { [line] = new(new(2026, 11, 15), 120m) },
            new Dictionary<long, int?>()), Balances.Revision);
        Pay(line, -50m);

        var page = await Page(browser, "/budget?van=Sam");

        Assert.DoesNotContain("less per month now", page);
    }

    [Theory]
    [InlineData("Sam", "250,00", 250)]
    [InlineData("Robin", "0", 0)]
    [InlineData("Robin", "250,00", 250)]
    public async Task Another_amount_on_the_page_of_a_line_is_saved_when_the_answer_stays(
        string owner, string typed, int there)
    {
        var browser = await SignedIn();
        var line = Add("Coat", LineKind.Reserve, 360m, 48);
        There(line, 210m);

        var saved = await Correct(browser, line, owner, typed);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(there, Balances.ReserveStarts()[line].Amount);
        Assert.Equal(owner, Budget.Lines().Single().Owner);
    }

    [Fact]
    public async Task A_wrong_amount_on_the_page_of_a_line_is_said_when_the_answer_stays()
    {
        var browser = await SignedIn();
        var line = Add("Coat", LineKind.Reserve, 360m, 48);
        There(line, 210m);

        var page = await Read(await Correct(browser, line, "Sam", "much"));

        Assert.Contains("This is not an amount.", page);
        Assert.Equal(210m, Balances.ReserveStarts()[line].Amount);
    }

    [Fact]
    public async Task The_list_asked_once_shows_the_known_amount_and_a_line_can_stay_saving()
    {
        var browser = await SignedIn();
        var coat = Add("Coat", LineKind.Reserve, 360m, 48);
        var holiday = Add("Holiday", LineKind.Saving, 50m, 1);
        There(coat, 210m);
        Pay(coat, -10m);
        Waits(coat, holiday);
        var asked = await Page(browser, "/budget?van=Sam");

        var saved = await Answer(browser, (coat, "Reserve", "200,00"), (holiday, "Saving", ""));

        Assert.Contains("name=\"Answers[0].There\" value=\"200,00\"", asked);
        Assert.Single(Regex.Matches(asked, "<option value=\"Saving\""));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([LineKind.Reserve, LineKind.Saving], Budget.Lines().Select(line => line.Kind));
        Assert.Contains("value=\"200,00\"", await Page(browser, $"/budget/regel/{coat}"));
    }

    private void Pay(long line, decimal amount)
    {
        Transactions.AddAccount("NL00TEST0123456789", "Sam's account", AccountKind.Personal, "Sam");
        var payment = Transactions.Import([new BankTransaction("NL00TEST0123456789", "1", Today, amount, "", "Shop", "", "",
            null, null)], "sam.csv", User).Added.Single();
        Transactions.Place(payment.Id, new Placement.OnLines([(line, amount)]), new PlacedBy.Person(User));
    }

    private async Task<HttpResponseMessage> Correct(HttpClient browser, long line, string owner, string there)
    {
        var shown = Regex.Match(await Page(browser, $"/budget/regel/{line}"), "name=\"Carried\" value=\"([^\"]*)\"")
            .Groups[1].Value;
        return await TemporaryHost.Submit(browser, $"/budget/regel/{line}", $"/budget/regel/{line}?handler=Correct",
            ("Kind", "Reserve"), ("Owner", owner), ("There", there), ("Carried", shown),
            ("Confirmed", owner), ("Seen", $"{Budget.Changes().Max(change => change.Id)}"));
    }

    private long Add(string name, LineKind kind, decimal amount, int months) => Budget.AddLine(
        new NewLine("Sam", "Looks", name, null, kind, new AmountVersion(amount, Rhythm.EveryMonths(months), null)), User);

    private void There(long line, decimal amount) => Balances.Save(new PotSettings(null,
        new Dictionary<long, ReserveStart> { [line] = new(Today, amount) }, new Dictionary<long, int?>()), Balances.Revision);

    private void Waits(params long[] lines)
    {
        using var connection = _host.Services.GetRequiredService<Database>().Open();
        foreach (var line in lines)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"INSERT INTO to_ask(line_id) VALUES ({line})";
            command.ExecuteNonQuery();
        }
    }

    private Task<HttpResponseMessage> Choose(HttpClient browser, string account) => TemporaryHost.Submit(browser,
        "/budget?van=Sam", "/budget?van=Sam&handler=SavedIn", ("account", account));

    private Task<HttpResponseMessage> Answer(HttpClient browser, params (long Line, string Kind, string There)[] answers) =>
        TemporaryHost.Submit(browser, "/budget?van=Sam", "/budget?van=Sam&handler=Answers",
            [.. answers.SelectMany((answer, index) => new[]
            {
                ($"Answers[{index}].Line", $"{answer.Line}"), ($"Answers[{index}].Kind", answer.Kind),
                ($"Answers[{index}].There", answer.There),
            }), ("Seen", $"{Budget.Changes().Max(change => change.Id)}")]);

    private static async Task<string> Page(HttpClient browser, string path) => await Read(await browser.GetAsync(path));

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        return browser;
    }
}
