using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BudgetPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public BudgetPageTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_page_shows_the_total_of_each_group_and_of_all_with_the_cents_of_PerYear()
    {
        var browser = await SignedIn();
        Add("Wonen", "Stroom", 28, Rhythm.EveryWeeks(4));
        Add("Wonen", "Water", 20, Rhythm.Monthly);
        Add("Vervoer", "Wegenbelasting", 90, Rhythm.EveryMonths(3));

        var page = await Page(browser, "/budget");

        var lines = Store.Lines();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var home = lines.Where(line => line.Group == "Wonen").Sum(line => line.PerYear(today));
        var all = lines.Sum(line => line.PerYear(today));
        Assert.Contains($"<span class=\"name\">Wonen</span><span class=\"sums\"><span>{Dutch.Euro(home / 12)} per maand</span> <span>{Dutch.Euro(home)} per jaar</span>", page);
        Assert.Contains($"<strong class=\"name\">Totaal</strong><span class=\"sums\"><span>{Dutch.Euro(all / 12)} per maand</span> <span>{Dutch.Euro(all)} per jaar</span>", page);
        Assert.Contains("€ 28,00 elke 4 weken", page);
        Assert.Contains("€ 20,00 per maand", page);
        Assert.Contains("€ 90,00 elke 3 maanden", page);
        Assert.Contains("aria-current=\"page\">Budget</a>", page);
        Assert.DoesNotContain("niet dat van vandaag", page);
        Assert.DoesNotContain("Afrondingsverschil", page);
    }

    [Fact]
    public async Task A_past_date_shows_the_amounts_of_that_date_and_says_so()
    {
        var browser = await SignedIn();
        var id = Add("Wonen", "Water", 20, Rhythm.Monthly);
        Store.ChangeAmount(id, new AmountVersion(35, Rhythm.Monthly, new DateOnly(2026, 7, 1)), null, User);

        var past = await Page(browser, "/budget?datum=2026-06-30");
        var now = await Page(browser, "/budget");

        Assert.Contains("zoals het was op 30 juni 2026, niet dat van vandaag", past);
        Assert.Contains("De bedragen zijn van die datum, de namen zijn die van nu.", past);
        Assert.Contains("€ 20,00 per maand", past);
        Assert.DoesNotContain("€ 35,00", past);
        Assert.Contains("€ 35,00 per maand", now);
    }

    [Theory]
    [InlineData("/budget?datum=31-12-2026", "Die datum klopt niet: “31-12-2026”. Je ziet het budget van vandaag.")]
    [InlineData("/budget?datum=2026-02-30", "Die datum klopt niet: “2026-02-30”.")]
    [InlineData("/budget?van=Onbekend", "Er is geen budget van “Onbekend”. Je ziet het gezamenlijke budget.")]
    public async Task A_wrong_filter_shows_a_message_and_the_default_budget(string path, string message)
    {
        var browser = await SignedIn();
        Add("Wonen", "Water", 20, Rhythm.Monthly);

        var page = await Page(browser, path);

        Assert.Contains(message, page);
        Assert.Contains("€ 240,00 per jaar", page);
    }

    [Fact]
    public async Task A_person_sees_their_own_lines_and_below_them_the_incomes_and_shares()
    {
        var browser = await SignedIn();
        Add("Wonen", "Water", 100, Rhythm.Monthly);
        Add("Hobby", "Sportschool", 25, Rhythm.Monthly, "Robin");
        Store.AddIncome(new Income("Robin", 3000, null), User);
        Store.AddIncome(new Income("Kim", 2000, null), User);

        var page = await Page(browser, "/budget?van=Robin");

        Assert.Contains("Sportschool", page);
        Assert.DoesNotContain("Water", page);
        Assert.Contains("Inkomen: € 3.000,00 per maand", page);
        Assert.Contains("Aandeel: 60%, dat is € 60,00 per maand", page);
        Assert.Contains("Aandeel: 40%, dat is € 40,00 per maand", page);
    }

    [Fact]
    public async Task A_name_with_markup_is_shown_as_text()
    {
        var browser = await SignedIn();
        Add("<script>g</script>", "<script>n</script>", 1, Rhythm.Monthly, "<script>o</script>");

        var page = await browser.GetStringAsync("/budget?van=%3Cscript%3Eo%3C%2Fscript%3E&datum=%3Cscript%3E");

        Assert.DoesNotContain("<script", page);
        Assert.Contains("&lt;script&gt;g&lt;/script&gt;", page);
        Assert.Contains("&lt;script&gt;n&lt;/script&gt;", page);
        Assert.Contains("&lt;script&gt;o&lt;/script&gt;", page);
    }

    [Fact]
    public async Task An_empty_budget_points_to_the_start_sheet()
    {
        var browser = await SignedIn();

        var page = await Page(browser, "/budget");

        Assert.Contains("Er is nog geen budget", page);
        Assert.Contains("startblad", page);
        Assert.DoesNotContain("Totaal", page);
    }

    [Fact]
    public async Task A_line_with_parts_shows_each_part_under_the_line()
    {
        var browser = await SignedIn();
        Add("Wonen", "Hypotheek", 600, Rhythm.Monthly, part: "Rente");
        Add("Wonen", "Hypotheek", 400, Rhythm.Monthly, part: "Aflossing");
        Add("Wonen", "Hypotheek", 10, Rhythm.Monthly);

        var page = WithoutSpaceAroundTags(await Page(browser, "/budget"));

        Assert.Contains(
            "<span class=\"name\">Hypotheek</span>" + Sums("€ 1.010,00", "€ 12.120,00") + "</div><ul class=\"lines\">"
            + Line(1, "Rente", "€ 600,00 per maand", "€ 600,00", "€ 7.200,00")
            + Line(2, "Aflossing", "€ 400,00 per maand", "€ 400,00", "€ 4.800,00")
            + Line(3, "Zonder onderdeel", "€ 10,00 per maand", "€ 10,00", "€ 120,00")
            + "</ul>",
            page);
    }

    [Fact]
    public async Task A_refund_says_so_and_lowers_the_total()
    {
        var browser = await SignedIn();
        Add("Belasting", "Aanslag", 50, Rhythm.Monthly);
        Add("Belasting", "Aangifte", 120, Rhythm.EveryMonths(12), kind: LineKind.Refund);

        var page = WithoutSpaceAroundTags(await Page(browser, "/budget"));

        Assert.Contains(Line(2, "Aangifte", "Teruggave: € 120,00 per jaar", "-€ 10,00", "-€ 120,00"), page);
        Assert.Contains("<strong class=\"name\">Totaal</strong>" + Sums("€ 40,00", "€ 480,00"), page);
    }

    [Fact]
    public async Task Groups_that_do_not_add_up_to_the_total_show_the_rounding_difference()
    {
        var browser = await SignedIn();
        Add("Eerste", "Een", 100, Rhythm.EveryMonths(12));
        Add("Tweede", "Twee", 100, Rhythm.EveryMonths(12));
        Add("Derde", "Drie", 100, Rhythm.EveryMonths(12));

        var page = WithoutSpaceAroundTags(await Page(browser, "/budget"));

        Assert.Contains(
            "<div class=\"row\"><span class=\"name\">Afrondingsverschil</span>" + Sums("€ 0,01", "€ 0,00") + "</div>"
            + "<div class=\"row\"><strong class=\"name\">Totaal</strong>" + Sums("€ 25,00", "€ 300,00"),
            page);
    }

    [Fact]
    public async Task Lines_that_do_not_add_up_to_their_group_show_the_rounding_difference_in_the_group()
    {
        var browser = await SignedIn();
        Add("Wonen", "Een", 100, Rhythm.EveryMonths(12));
        Add("Wonen", "Twee", 100, Rhythm.EveryMonths(12));
        Add("Wonen", "Drie", 100, Rhythm.EveryMonths(12));

        var page = WithoutSpaceAroundTags(await Page(browser, "/budget"));

        Assert.Contains(
            "</li></ul><div class=\"row\"><span class=\"name\">Afrondingsverschil</span>" + Sums("€ 0,01", "€ 0,00") + "</div></details>",
            page);
    }

    [Fact]
    public async Task A_future_date_shows_the_amounts_that_start_later_and_says_so()
    {
        var browser = await SignedIn();
        var id = Add("Wonen", "Water", 20, Rhythm.Monthly);
        Store.ChangeAmount(id, new AmountVersion(35, Rhythm.Monthly, new DateOnly(2999, 1, 1)), null, User);

        var future = await Page(browser, "/budget?datum=2999-01-01");
        var now = await Page(browser, "/budget");

        Assert.Contains("zoals het wordt op 1 januari 2999, niet dat van vandaag", future);
        Assert.Contains("€ 35,00 per maand", future);
        Assert.DoesNotContain("€ 20,00", future);
        Assert.DoesNotContain("€ 35,00", now);
    }

    [Fact]
    public async Task A_date_without_lines_says_that_the_budget_holds_nothing()
    {
        var browser = await SignedIn();
        var id = Add("Wonen", "Water", 20, Rhythm.Monthly);
        Store.StopLine(id, new DateOnly(2026, 7, 1), User);

        var page = await Page(browser, "/budget?datum=2026-07-01");

        Assert.Contains("In dit budget staat op deze datum niets.", page);
        Assert.DoesNotContain("Totaal", page);
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(string group, string name, decimal amount, Rhythm rhythm, string owner = BudgetView.Joint,
        string? part = null, LineKind kind = LineKind.Bill) =>
        Store.AddLine(new NewLine(owner, group, name, part, kind, new AmountVersion(amount, rhythm, null)), User);

    private static string Sums(string perMonth, string perYear) =>
        $"<span class=\"sums\"><span>{perMonth} per maand</span><span>{perYear} per jaar</span></span>";

    private static string Line(long id, string name, string amount, string perMonth, string perYear) =>
        $"<li><div class=\"row\"><span class=\"name\"><a href=\"/budget/regel/{id}\">{name}</a><small>{amount}</small></span>{Sums(perMonth, perYear)}</div></li>";

    private static string WithoutSpaceAroundTags(string page) => Regex.Replace(page, @"(?<=>)\s+|\s+(?=<)", "");

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
