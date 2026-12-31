using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class HistoryPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public HistoryPageTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Three_changes_of_one_line_are_newest_first_with_old_and_new_amount()
    {
        var browser = await SignedIn();
        var id = Add("Inboedel", 20);
        Change(id, 25, 2027);
        Change(id, 30, 2028);

        var rows = Rows(await Page(browser, $"/budget/geschiedenis?regel={id}"));

        Assert.Equal(3, rows.Count);
        Assert.Contains("Sam: amount changed", rows[0]);
        Assert.Contains("<dt>Old amount</dt><dd>€ 25<small>,00</small> per month</dd>", rows[0]);
        Assert.Contains("<dt>New amount</dt><dd>€ 30<small>,00</small> per month</dd>", rows[0]);
        Assert.Contains("<dt>From</dt><dd>1 January 2028</dd>", rows[0]);
        Assert.Contains("<dt>Difference per year</dt><dd>+€ 60<small>,00</small> (+20%)</dd>", rows[0]);
        Assert.Contains("<dt>Note</dt><dd>Premie 2028</dd>", rows[0]);
        Assert.Contains("<dt>Old amount</dt><dd>€ 20<small>,00</small> per month</dd>", rows[1]);
        Assert.Contains("<dt>New amount</dt><dd>€ 25<small>,00</small> per month</dd>", rows[1]);
        Assert.Contains("<dt>Difference per year</dt><dd>+€ 60<small>,00</small> (+25%)</dd>", rows[1]);
        Assert.Contains("<dt>Old amount</dt><dd>none</dd>", rows[2]);
        Assert.Contains("<dt>New amount</dt><dd>€ 20<small>,00</small> per month</dd>", rows[2]);
        Assert.Contains("<dt>Difference per year</dt><dd>+€ 240<small>,00</small></dd>", rows[2]);
        Assert.DoesNotContain("%", rows[2]);
    }

    [Fact]
    public async Task A_calculated_amount_says_so_in_the_history()
    {
        var browser = await SignedIn();
        var id = Add("Water", 20);
        var calculation = new Calculation(
            [new CalcRow("Water", "Supply", null, CalcKind.PerMonth, 25m, null, null, null, null)],
            new Dictionary<string, decimal>());
        Store.UseCalculation(id, calculation, Rhythm.Monthly, new DateOnly(2027, 1, 1), User);

        var rows = Rows(await Page(browser, $"/budget/geschiedenis?regel={id}"));

        Assert.Contains("Sam: calculated", rows[0]);
        Assert.Contains("<dt>New amount</dt><dd>€ 25<small>,00</small> per month</dd>", rows[0]);
    }

    [Fact]
    public async Task A_stopped_line_stays_with_the_amount_it_had_when_it_was_stopped()
    {
        var browser = await SignedIn();
        var id = Add("Krant", 20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User, "Opgezegd");
        Change(id, 90, 2027);
        Store.StopLine(id, new DateOnly(2027, 5, 1), User);

        var rows = Rows(await Page(browser, "/budget/geschiedenis"));

        Assert.Equal(4, rows.Count);
        Assert.Contains("stop date moved, was 1 March 2027", rows[0]);
        Assert.Contains("line stopped", rows[2]);
        Assert.Contains("<dt>Old amount</dt><dd>€ 20<small>,00</small> per month</dd>", rows[2]);
        Assert.Contains("<dt>New amount</dt><dd>none</dd>", rows[2]);
        Assert.Contains("<dt>From</dt><dd>1 March 2027</dd>", rows[2]);
        Assert.Contains("<dt>Difference per year</dt><dd>-€ 240<small>,00</small> (-100%)</dd>", rows[2]);
        Assert.Contains("<dt>Note</dt><dd>Opgezegd</dd>", rows[2]);
    }

    [Fact]
    public async Task Every_change_is_on_the_page_also_renames_and_incomes()
    {
        var browser = await SignedIn();
        var id = Add("Water", 20);
        Store.Rename(id, "Wonen", "Drinkwater", null, User);
        Store.AddIncome(new Income("Robin", 3000, null), User);
        Store.AddIncome(new Income("Robin", 3300, new DateOnly(2027, 3, 1)), User);

        var page = await Page(browser, "/budget/geschiedenis");

        foreach (var change in Store.Changes())
            Assert.Contains($"id=\"wijziging-{change.Id}\"", page);
        var rows = Rows(page);
        Assert.Contains("Income of Robin", rows[0]);
        Assert.Contains("<dt>Difference per year</dt><dd>+€ 3.600<small>,00</small> (+10%)</dd>", rows[0]);
        Assert.Contains("name changed from Wonen / Water to Wonen / Drinkwater", rows[2]);
        Assert.Contains($"<a href=\"/budget/geschiedenis?regel={id}\">Wonen / Drinkwater (Joint)</a>", rows[3]);
    }

    [Fact]
    public async Task The_link_of_a_line_shows_only_that_line()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        Add("Krant", 30);
        Store.AddIncome(new Income("Robin", 3000, null), User);

        var page = await Page(browser, $"/budget/geschiedenis?regel={water}");

        Assert.Contains("Water", Assert.Single(Rows(page)));
        Assert.DoesNotContain("Krant", page);
        Assert.Contains($"href=\"/budget/geschiedenis?regel={water}\"", await Page(browser, $"/budget/regel/{water}"));
        Assert.Contains("href=\"/budget/geschiedenis\"", await Page(browser, "/budget"));
    }

    [Fact]
    public async Task A_page_holds_fifty_rows_and_links_to_the_older_ones()
    {
        var browser = await SignedIn();
        var id = Add("Water", 20);
        for (var amount = 1; amount <= 50; amount++)
            Change(id, amount, 2027);

        var first = await Page(browser, $"/budget/geschiedenis?regel={id}");
        var second = await Page(browser, $"/budget/geschiedenis?regel={id}&pagina=2");

        Assert.Equal(50, Rows(first).Count);
        Assert.Contains($"href=\"/budget/geschiedenis?regel={id}&pagina=2\">Older</a>", first);
        Assert.Contains("line added", Assert.Single(Rows(second)));
        Assert.Contains($"href=\"/budget/geschiedenis?regel={id}&pagina=1\">Newer</a>", second);
    }

    [Theory]
    [InlineData("regel=99", "There is no budget line “99”. You see all changes.")]
    [InlineData("regel=abc", "There is no budget line “abc”. You see all changes.")]
    [InlineData("pagina=2", "There is no page “2”. You see the newest changes.")]
    [InlineData("pagina=0", "There is no page “0”. You see the newest changes.")]
    public async Task A_line_or_page_that_does_not_exist_says_so(string query, string warning)
    {
        var browser = await SignedIn();
        Add("Water", 20);

        var page = await Page(browser, $"/budget/geschiedenis?{query}");

        Assert.Contains(warning, page);
        Assert.Single(Rows(page));
    }

    [Fact]
    public async Task Without_changes_the_page_says_so()
    {
        var browser = await SignedIn();

        Assert.Contains("Nothing has changed yet.", await Page(browser, "/budget/geschiedenis"));
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(string name, decimal amount) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", name, null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private void Change(long id, decimal amount, int year) => Store.ChangeAmount(
        id, new AmountVersion(amount, Rhythm.Monthly, new DateOnly(year, 1, 1)), $"Premie {year}", User);

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        _host.Microsoft.Claims["name"] = "Sam";
        await _host.SignIn(browser, Listed);
        return browser;
    }

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private static List<string> Rows(string page) => Row().Matches(page).Select(match => match.Value).ToList();

    [GeneratedRegex("<li class=\"card\" id=\"wijziging-[0-9]+\">.*?</li>", RegexOptions.Singleline)]
    private static partial Regex Row();
}
