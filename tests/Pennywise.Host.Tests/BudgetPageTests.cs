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
        Assert.Matches($"<span class=\"name\">Wonen</span><svg.*?</svg>{Regex.Escape(Sums(Dutch.Euro(home / 12), Dutch.Euro(home)))}</summary>", WithoutSpaceAroundTags(page));
        Assert.Contains(Total(Dutch.Euro(all / 12), Dutch.Euro(all)), WithoutSpaceAroundTags(page));
        Assert.Contains("<span class=\"how\">every 4 weeks</span>", page);
        Assert.Contains("<span class=\"how\">every month</span>", page);
        Assert.Contains("<span class=\"how\"><span class=\"ask1\"><label>in which month?", page);
        Assert.Matches("aria-current=\"true\">(?:(?!</a>).)*>Budget</span></a>", page);
        Assert.Matches("aria-current=\"page\">(?:(?!</a>).)*>Lines</span></a>", page);
        Assert.Contains("3 lines, as of today.", page);
        Assert.DoesNotContain("not that of today", page);
        Assert.DoesNotContain("Rounding difference", page);
    }

    [Fact]
    public async Task A_past_date_shows_the_amounts_of_that_date_and_says_so()
    {
        var browser = await SignedIn();
        var id = Add("Wonen", "Water", 20, Rhythm.Monthly);
        Store.ChangeAmount(id, new AmountVersion(35, Rhythm.Monthly, new DateOnly(2026, 7, 1)), null, User);

        var past = await Page(browser, "/budget?datum=2026-06-30");
        var now = await Page(browser, "/budget");

        Assert.Contains("as it was on 30 June 2026, not that of today", past);
        Assert.Contains("The amounts are of that date, the names are those of now.", past);
        Assert.Contains("€ 20<small>,00</small>", past);
        Assert.DoesNotContain("€ 35<small>,00</small>", past);
        Assert.Contains("€ 35<small>,00</small>", now);
    }

    [Theory]
    [InlineData("/budget?datum=31-12-2026", "That date is not right: “31-12-2026”. You see the budget of today.")]
    [InlineData("/budget?datum=2026-02-30", "That date is not right: “2026-02-30”.")]
    [InlineData("/budget?van=Onbekend", "There is no budget of “Onbekend”. You see the joint budget.")]
    public async Task A_wrong_filter_shows_a_message_and_the_default_budget(string path, string message)
    {
        var browser = await SignedIn();
        Add("Wonen", "Water", 20, Rhythm.Monthly);

        var page = await Page(browser, path);

        Assert.Contains(message, page);
        Assert.Contains("€ 240<small>,00</small>", page);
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
        var rows = WithoutSpaceAroundTags(page);
        Assert.Contains("<bdi>Robin</bdi></span><span class=\"n\">60%</span>" + Number("€ 3.000,00") + "<span class=\"n\">€ 60<small>,00</small></span>", rows);
        Assert.Contains("<bdi>Kim</bdi></span><span class=\"n\">40%</span>" + Number("€ 2.000,00") + "<span class=\"n\">€ 40<small>,00</small></span>", rows);
    }

    [Fact]
    public async Task A_name_with_markup_is_shown_as_text()
    {
        var browser = await SignedIn();
        Add("<script>g</script>", "<script>n</script>", 1, Rhythm.Monthly, "<script>o</script>");

        var page = await browser.GetStringAsync("/budget?van=%3Cscript%3Eo%3C%2Fscript%3E&datum=%3Cscript%3E");

        Assert.Equal(["<script src=\"/menu.js\"", "<script src=\"/drop.js\"", "<script src=\"/edit.js\""],
            Regex.Matches(page, "<script[^>]*?(?=(?: defer)?></script>)|<script").Select(match => match.Value));
        Assert.Contains("&lt;script&gt;g&lt;/script&gt;", page);
        Assert.Contains("&lt;script&gt;n&lt;/script&gt;", page);
        Assert.Contains("&lt;script&gt;o&lt;/script&gt;", page);
    }

    [Fact]
    public async Task An_empty_budget_points_to_the_start_sheet()
    {
        var browser = await SignedIn();

        var page = await Page(browser, "/budget");

        Assert.Contains("There is no budget yet", page);
        Assert.Contains("start sheet", page);
        Assert.DoesNotContain("Total", page);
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
            "<div class=\"r line\"><span class=\"name\">Hypotheek</span><span></span>" + Sums("€ 1.010,00", "€ 12.120,00") + "</div>"
            + Line(1, "Rente", "every month", "€ 600,00", "€ 7.200,00")
            + Line(2, "Aflossing", "every month", "€ 400,00", "€ 4.800,00")
            + Line(3, "Other", "every month", "€ 10,00", "€ 120,00"),
            page);
    }

    [Fact]
    public async Task A_refund_says_so_and_lowers_the_total()
    {
        var browser = await SignedIn();
        Add("Belasting", "Aanslag", 50, Rhythm.Monthly);
        Add("Belasting", "Aangifte", 120, Rhythm.EveryMonths(12), kind: LineKind.Refund);

        var page = WithoutSpaceAroundTags(await Page(browser, "/budget"));

        Assert.Contains(Line(2, "Aangifte", "every year · refund", "-€ 10,00", "-€ 120,00", "leaf"), page);
        Assert.Contains(Total("€ 40,00", "€ 480,00"), page);
    }

    [Fact]
    public async Task Groups_are_from_large_to_small_with_a_bar_and_closed()
    {
        var browser = await SignedIn();
        Add("Small", "A", 25, Rhythm.Monthly);
        Add("Large", "B", 100, Rhythm.Monthly);

        var page = await Page(browser, "/budget");

        Assert.True(page.IndexOf(">Large<", StringComparison.Ordinal) < page.IndexOf(">Small<", StringComparison.Ordinal));
        Assert.Contains("aria-label=\"80% of the total\" width=\"100%\" height=\"6\"><rect width=\"100%\"", page);
        Assert.Contains("<rect width=\"25%\"", page);
        Assert.DoesNotContain("<details open", page);
    }

    [Fact]
    public async Task Each_owner_has_a_tab_that_keeps_the_date()
    {
        var browser = await SignedIn();
        Add("Home", "Water", 20, Rhythm.Monthly);
        Add("Hobby", "Gym", 25, Rhythm.Monthly, "Robin");

        var page = await Page(browser, "/budget?van=Robin&datum=2999-01-01");

        Assert.Contains("<a href=\"/budget?van=joint&datum=2999-01-01\">Joint</a>", page);
        Assert.Contains("<a href=\"/budget?van=Robin&datum=2999-01-01\" aria-current=\"page\">Robin</a>", page);
    }

    [Theory]
    [InlineData("Eerste", "Tweede", "Derde")]
    [InlineData("Wonen", "Wonen", "Wonen")]
    public async Task Rows_that_do_not_add_up_get_one_line_below_the_table_and_no_extra_row(params string[] groups)
    {
        var browser = await SignedIn();
        foreach (var (group, index) in groups.Select((group, index) => (group, index)))
            Add(group, $"Line {index}", 100, Rhythm.EveryMonths(12));

        var page = WithoutSpaceAroundTags(await Page(browser, "/budget"));

        Assert.DoesNotContain("Rounding difference", page);
        Assert.Contains(
            "</details>" + Total("€ 25,00", "€ 300,00") + "</div><p class=\"hint muted\">Rows are rounded to the cent, the total is exact.</p>",
            page);
        Assert.Single(Regex.Matches(page, "Rows are rounded"));
    }

    [Fact]
    public async Task Rows_that_add_up_exactly_get_no_line_below_the_table()
    {
        var browser = await SignedIn();
        Add("Wonen", "Een", 120, Rhythm.EveryMonths(12));
        Add("Wonen", "Twee", 20, Rhythm.Monthly);

        var page = await Page(browser, "/budget");

        Assert.DoesNotContain("Rows are rounded", page);
        Assert.DoesNotContain("do not add up", page);
    }

    [Fact]
    public async Task A_future_date_shows_the_amounts_that_start_later_and_says_so()
    {
        var browser = await SignedIn();
        var id = Add("Wonen", "Water", 20, Rhythm.Monthly);
        Store.ChangeAmount(id, new AmountVersion(35, Rhythm.Monthly, new DateOnly(2999, 1, 1)), null, User);

        var future = await Page(browser, "/budget?datum=2999-01-01");
        var now = await Page(browser, "/budget");

        Assert.Contains("as it will be on 1 January 2999, not that of today", future);
        Assert.Contains("€ 35<small>,00</small>", future);
        Assert.DoesNotContain("€ 20<small>", future);
        Assert.DoesNotContain("€ 35<small>", now);
    }

    [Fact]
    public async Task A_date_without_lines_says_that_the_budget_holds_nothing()
    {
        var browser = await SignedIn();
        var id = Add("Wonen", "Water", 20, Rhythm.Monthly);
        Store.StopLine(id, new DateOnly(2026, 7, 1), User);

        var page = await Page(browser, "/budget?datum=2026-07-01");

        Assert.Contains("This budget has nothing on this date.", page);
        Assert.DoesNotContain("Total", page);
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(string group, string name, decimal amount, Rhythm rhythm, string owner = BudgetView.Joint,
        string? part = null, LineKind kind = LineKind.Bill) =>
        Store.AddLine(new NewLine(owner, group, name, part, kind, new AmountVersion(amount, rhythm, null)), User);

    private static string Number(string amount) => $"<span class=\"n\">{amount[..^3]}<small>{amount[^3..]}</small></span>";

    private static string Sums(string perMonth, string perYear) => Number(perMonth) + Number(perYear);

    private static string Total(string perMonth, string perYear) =>
        "<div class=\"r sum\"><span class=\"name\">Total</span><span></span>" + Sums(perMonth, perYear) + "</div>";

    private static string Line(long id, string name, string how, string perMonth, string perYear, string level = "part") =>
        $"<details class=\"edit\" id=\"regel-{id}\"><summary class=\"r {level}\"><span class=\"name\">{name}</span><span class=\"how\">{how}</span>{Sums(perMonth, perYear)}</summary></details>";

    private static string WithoutSpaceAroundTags(string page) => Regex.Replace(
        Regex.Replace(page, "<form method=\"post\" action=\"/budget\\?.*?</form>", "", RegexOptions.Singleline),
        @"(?<=>)\s+|\s+(?=<)", "");

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
