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
        Assert.Contains("Sam: bedrag gewijzigd", rows[0]);
        Assert.Contains("<dt>Oud bedrag</dt><dd>€ 25,00 per maand</dd>", rows[0]);
        Assert.Contains("<dt>Nieuw bedrag</dt><dd>€ 30,00 per maand</dd>", rows[0]);
        Assert.Contains("<dt>Vanaf</dt><dd>1 januari 2028</dd>", rows[0]);
        Assert.Contains("<dt>Verschil per jaar</dt><dd>+€ 60,00 (+20%)</dd>", rows[0]);
        Assert.Contains("<dt>Notitie</dt><dd>Premie 2028</dd>", rows[0]);
        Assert.Contains("<dt>Oud bedrag</dt><dd>€ 20,00 per maand</dd>", rows[1]);
        Assert.Contains("<dt>Nieuw bedrag</dt><dd>€ 25,00 per maand</dd>", rows[1]);
        Assert.Contains("<dt>Verschil per jaar</dt><dd>+€ 60,00 (+25%)</dd>", rows[1]);
        Assert.Contains("<dt>Oud bedrag</dt><dd>geen</dd>", rows[2]);
        Assert.Contains("<dt>Nieuw bedrag</dt><dd>€ 20,00 per maand</dd>", rows[2]);
        Assert.Contains("<dt>Verschil per jaar</dt><dd>+€ 240,00</dd>", rows[2]);
        Assert.DoesNotContain("%", rows[2]);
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
        Assert.Contains("stopdatum verplaatst, was 1 maart 2027", rows[0]);
        Assert.Contains("regel gestopt", rows[2]);
        Assert.Contains("<dt>Oud bedrag</dt><dd>€ 20,00 per maand</dd>", rows[2]);
        Assert.Contains("<dt>Nieuw bedrag</dt><dd>geen</dd>", rows[2]);
        Assert.Contains("<dt>Vanaf</dt><dd>1 maart 2027</dd>", rows[2]);
        Assert.Contains("<dt>Verschil per jaar</dt><dd>-€ 240,00 (-100%)</dd>", rows[2]);
        Assert.Contains("<dt>Notitie</dt><dd>Opgezegd</dd>", rows[2]);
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
        Assert.Contains("Inkomen van Robin", rows[0]);
        Assert.Contains("<dt>Verschil per jaar</dt><dd>+€ 3.600,00 (+10%)</dd>", rows[0]);
        Assert.Contains("naam gewijzigd van Wonen / Water naar Wonen / Drinkwater", rows[2]);
        Assert.Contains($"<a href=\"/budget/geschiedenis?regel={id}\">Wonen / Drinkwater (Gezamenlijk)</a>", rows[3]);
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
        Assert.Contains($"href=\"/budget/geschiedenis?regel={id}&pagina=2\">Ouder</a>", first);
        Assert.Contains("regel toegevoegd", Assert.Single(Rows(second)));
        Assert.Contains($"href=\"/budget/geschiedenis?regel={id}&pagina=1\">Nieuwer</a>", second);
    }

    [Theory]
    [InlineData("regel=99", "Er is geen budgetregel “99”. Je ziet alle wijzigingen.")]
    [InlineData("regel=abc", "Er is geen budgetregel “abc”. Je ziet alle wijzigingen.")]
    [InlineData("pagina=2", "Er is geen bladzijde “2”. Je ziet de nieuwste wijzigingen.")]
    [InlineData("pagina=0", "Er is geen bladzijde “0”. Je ziet de nieuwste wijzigingen.")]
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

        Assert.Contains("Er is nog niets gewijzigd.", await Page(browser, "/budget/geschiedenis"));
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
