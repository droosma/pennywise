using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed partial class HistoryPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public HistoryPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = new FakeTimeProvider(new DateTimeOffset(2035, 12, 31, 12, 0, 0, TimeSpan.Zero));
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_page_starts_with_the_difference_and_has_one_row_for_each_change()
    {
        var water = Add("Water", 20);
        var paper = Add("Krant", 30);
        NextDay();
        Change(water, 25, new(2036, 8, 1));
        Change(water, 30, new(2037, 1, 1));
        Store.StopLine(paper, new DateOnly(2036, 9, 1), User, "Cancelled");
        Store.AddLine(new NewLine(BudgetView.Joint, "Wonen", "Pest control", null, LineKind.Bill,
            new AmountVersion(180, Rhythm.Yearly, new DateOnly(2036, 3, 1))), User);
        Clock.SetUtcNow(new DateTimeOffset(2036, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var browser = await SignedIn();

        var page = await Page(browser, "/budget/geschiedenis");

        Assert.Contains("<h1>What changed in the budget</h1>", page);
        Assert.Contains("<b>− € 10<small>,00</small></b>", page);
        Assert.Contains("€ 50<small>,00</small> at the start", page);
        Assert.Contains("€ 40<small>,00</small> now", page);
        var rows = Rows(page);
        Assert.Equal(4, rows.Count);
        Assert.Equal(["Krant", "Water", "Pest control", "Water"], rows.Select(Name));
        Assert.Contains("<span class=\"n is\">stopped</span>", rows[0]);
        Assert.Contains("“Cancelled”", rows[0]);
        Assert.Contains($"Typed by Sam on 1 January 2036. “Premie” <a href=\"/budget/regel/{water}\">Open the line</a>", rows[1]);
        Assert.Contains("<span class=\"n was\">new</span>", rows[2]);
        Assert.Contains("€ 180<small>,00</small><i>a year</i>", rows[2]);
        Assert.Matches("Together in 2036</span>[^\n]*\n?.*− € 10<small>,00</small>", page);
        Assert.True(page.IndexOf("Coming in 2037", StringComparison.Ordinal) > page.IndexOf("Together in 2036", StringComparison.Ordinal));
        Assert.DoesNotContain("another amount", page);
    }

    [Fact]
    public async Task The_imported_lines_are_not_in_the_list_and_the_page_says_when_the_budget_started()
    {
        _host.Time = new FakeTimeProvider(new DateTimeOffset(2036, 6, 30, 12, 0, 0, TimeSpan.Zero));
        var browser = await SignedIn();
        Store.FillEmpty(
            [new NewLine(BudgetView.Joint, "Wonen", "Water", null, LineKind.Bill, new AmountVersion(20, Rhythm.Monthly, null))],
            [new Income("Robin", 3000, null)], User);

        var page = await Page(browser, "/budget/geschiedenis");

        Assert.Contains("Your budget started on 30 June 2036. A change of an amount shows here from then on.", page);
        Assert.Empty(Rows(page));
        Assert.DoesNotContain("another amount", page);
    }

    [Fact]
    public async Task A_budget_that_started_halfway_the_year_counts_from_that_day()
    {
        _host.Time = new FakeTimeProvider(new DateTimeOffset(2036, 6, 30, 12, 0, 0, TimeSpan.Zero));
        var browser = await SignedIn();
        var water = Add("Water", 20);
        Change(water, 25, new(2036, 6, 30));

        var page = await Page(browser, "/budget/geschiedenis");

        Assert.Contains("In 2036, per month", page);
        Assert.DoesNotContain("since 30 June", page);
        Assert.Contains("<b>+ € 5<small>,00</small></b>", page);
        Assert.Contains("<span class=\"muted\">€ 20<small>,00</small> at the start, <a", page);
        Assert.DoesNotContain("datum=2036-06-30\">€ 20", page);
    }

    [Fact]
    public async Task The_start_of_a_budget_that_started_halfway_the_year_opens_the_budget_of_that_day()
    {
        _host.Time = new FakeTimeProvider(new DateTimeOffset(2036, 6, 30, 12, 0, 0, TimeSpan.Zero));
        var browser = await SignedIn();
        var water = Add("Water", 20);
        Change(water, 25, new(2036, 7, 1));
        Clock.Advance(TimeSpan.FromDays(2));

        var page = await Page(browser, "/budget/geschiedenis");

        Assert.Contains("In 2036, since 30 June, per month", page);
        Assert.Contains("datum=2036-06-30\">€ 20<small>,00</small> at the start</a>", page);
    }

    [Fact]
    public async Task An_earlier_year_shows_its_own_rows_and_the_amounts_at_its_start_and_end()
    {
        var browser = await SignedInWithTwoYears();

        var page = await Page(browser, "/budget/geschiedenis?jaar=2036");

        Assert.Contains("In 2036, per month", page);
        Assert.Contains("<b>+ € 105<small>,00</small></b>", page);
        Assert.Contains("datum=2035-12-31\">€ 150<small>,00</small> at the start</a>", page);
        Assert.Contains("datum=2036-12-31\">€ 255<small>,00</small> at the end</a>", page);
        Assert.Equal(["Water", "Roof"], Rows(page).Select(Name));
        Assert.DoesNotContain("Krant", page);
        Assert.DoesNotContain("Coming in", page);
        Assert.DoesNotContain("A reserve that is full", page);

        var newest = await Page(browser, "/budget/geschiedenis");

        Assert.Equal(["Krant", "Water"], Rows(newest).Select(Name));
        Assert.Contains("Coming in 2038", newest);
        Assert.Contains("A reserve that is full", newest);
    }

    [Fact]
    public async Task Biggest_first_puts_the_largest_difference_on_top()
    {
        var browser = await SignedInWithTwoYears();

        var page = await Page(browser, "/budget/geschiedenis?jaar=2036&volgorde=grootste");

        Assert.Equal(["Roof", "Water"], Rows(page).Select(Name));
    }

    [Fact]
    public async Task An_undone_change_is_not_shown()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        NextDay();
        var changes = Store.ChangeAmounts([water], [], new AmountVersion(25, Rhythm.Monthly, new DateOnly(2036, 8, 1)), User,
            Store.Changes().Max(change => change.Id));
        Store.Undo(changes, User);

        var page = await Page(browser, "/budget/geschiedenis");

        Assert.Empty(Rows(page));
        Assert.Contains("Your budget started on", page);
    }

    [Fact]
    public async Task Changes_without_another_amount_are_behind_one_link_and_a_moved_line_is_in_both_budgets()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        NextDay();
        Store.Rename(water, "Wonen", "Drinkwater", null, User);
        Store.CorrectLine(water, "Kim", LineKind.Bill, User, "Kim pays it", Store.Changes().Max(change => change.Id));

        var joint = await Page(browser, "/budget/geschiedenis");
        var kim = await Page(browser, "/budget/geschiedenis?van=Kim");

        Assert.Contains("<summary>1 change without another amount</summary>", joint);
        Assert.Contains("Owner: Joint → Kim. “Kim pays it”", joint);
        Assert.Contains("<summary>2 changes without another amount</summary>", kim);
        Assert.Contains("Name: Wonen / Water → Wonen / Drinkwater", kim);
    }

    [Fact]
    public async Task The_link_of_a_line_shows_only_that_line_without_the_total()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var paper = Add("Krant", 30);
        NextDay();
        Change(water, 25, new(2036, 8, 1));
        Change(paper, 35, new(2036, 8, 1));

        var page = await Page(browser, $"/budget/geschiedenis?regel={water}");

        Assert.Equal("Water", Name(Assert.Single(Rows(page))));
        Assert.DoesNotContain("Krant", page);
        Assert.DoesNotContain("Together in", page);
        Assert.DoesNotContain("at the start", page);
        Assert.Contains($"href=\"/budget/geschiedenis?regel={water}\"", await Page(browser, $"/budget/regel/{water}"));
        Assert.Contains("href=\"/budget/geschiedenis?van=joint\"", await Page(browser, "/budget"));
    }

    [Fact]
    public async Task A_full_reserve_says_what_the_budget_counts_now()
    {
        var roof = Store.AddLine(new NewLine(BudgetView.Joint, "Wonen", "Roof", null, LineKind.Reserve,
            new AmountVersion(1200, Rhythm.Yearly, null)), User);
        NextDay();
        Store.ChangeAmount(roof, new AmountVersion(2400, Rhythm.Yearly, new DateOnly(2036, 8, 1)), null, User);
        var balances = _host.Services.GetRequiredService<BalanceStore>();
        balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart> { [roof] = new(new DateOnly(2036, 10, 1), 2400m) },
            new Dictionary<long, int?>()), balances.Revision);

        Clock.SetUtcNow(new DateTimeOffset(2036, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var browser = await SignedIn();

        var page = await Page(browser, "/budget/geschiedenis");

        Assert.Contains("<b>+ € 100<small>,00</small></b>", page);
        Assert.Contains("The budget counts € 0<small>,00</small> now.", page);
    }

    [Theory]
    [InlineData("regel=99", "There is no budget line “99”. You see the joint budget.")]
    [InlineData("regel=abc", "There is no budget line “abc”. You see the joint budget.")]
    [InlineData("van=Nobody", "There is no budget of “Nobody”. You see the joint budget.")]
    [InlineData("jaar=1999", "There are no changes in “1999”. You see 2036.")]
    public async Task A_line_budget_or_year_that_does_not_exist_says_so(string query, string warning)
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        NextDay();
        Change(water, 25, new(2036, 8, 1));

        var page = await Page(browser, $"/budget/geschiedenis?{query}");

        Assert.Contains(warning, page);
        Assert.Single(Rows(page));
    }

    [Fact]
    public async Task An_income_after_the_first_day_is_listed_in_the_joint_budget_and_in_the_budget_of_its_owner()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);
        Store.AddIncome(new Income("Kim", 2000, null), User);
        NextDay();
        Store.AddIncome(new Income("Robin", 3300, new DateOnly(2036, 3, 1)), User);

        var joint = await Page(browser, "/budget/geschiedenis");
        var robin = await Page(browser, "/budget/geschiedenis?van=Robin");
        var kim = await Page(browser, "/budget/geschiedenis?van=Kim");

        foreach (var page in new[] { joint, robin })
        {
            Assert.Contains("<summary>1 change without another amount</summary>", page);
            Assert.Contains("<li>1 January 2036", page);
            Assert.Matches("<li>1 January 2036[^<]*, Sam: Income\\. [^<]*Robin[^<]*€ 3\\.300", page);
        }

        Assert.DoesNotContain("another amount", kim);
        Assert.DoesNotContain("3.300", kim);
    }

    [Fact]
    public async Task Parts_of_one_line_with_one_note_are_one_row_that_holds_each_part()
    {
        var browser = await SignedIn();
        var sewage = AddPart("Sewage", 10);
        var waste = AddPart("Waste", 20);
        var water = AddPart("Water", 30);
        NextDay();
        Change(sewage, 12, new(2036, 8, 1));
        Change(waste, 25, new(2036, 8, 1));
        Store.ChangeAmount(water, new AmountVersion(33, Rhythm.Monthly, new DateOnly(2036, 8, 1)), "Meter", User);

        var page = await Page(browser, "/budget/geschiedenis");

        var rows = Rows(page);
        Assert.Equal(2, rows.Count);
        var together = Assert.Single(rows, row => row.Contains("<small>Wonen, 2 parts</small>"));
        Assert.Equal("Local taxes", Name(together));
        var summary = together[..together.IndexOf("</summary>", StringComparison.Ordinal)];
        Assert.Contains("<span class=\"n was\">€ 30<small>,00</small>", summary);
        Assert.Contains("<span class=\"n is\">€ 37<small>,00</small>", summary);
        Assert.Contains("<span class=\"n d\">+ € 7<small>,00</small></span>", summary);
        var parts = together.Split("<div class=\"h part\">")[1..];
        Assert.Equal(2, parts.Length);
        AssertPart(parts[0], "Sewage", 10, 12, 2, sewage);
        AssertPart(parts[1], "Waste", 20, 25, 5, waste);
        var apart = Assert.Single(rows, row => row != together);
        Assert.DoesNotContain("parts</small>", apart);
        Assert.Contains("“Meter”", apart);
        Assert.Contains($"href=\"/budget/regel/{water}\"", apart);
    }

    [Fact]
    public async Task A_calculated_amount_says_so_in_its_row()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        NextDay();
        var calculation = new Calculation(
            [new CalcRow("Water", "Supply", null, CalcKind.PerMonth, 25m, null, null, null, null)],
            new Dictionary<string, decimal>());
        Store.UseCalculation(water, calculation, Rhythm.Monthly, new DateOnly(2036, 1, 1), User);

        var row = Assert.Single(Rows(await Page(browser, "/budget/geschiedenis")));

        Assert.Contains("Calculated.", row);
    }

    [Fact]
    public async Task Without_a_budget_the_page_says_so()
    {
        var browser = await SignedIn();

        Assert.Contains("There is no budget yet.", await Page(browser, "/budget/geschiedenis"));
    }

    [Fact]
    public async Task The_rows_add_up_to_the_difference_for_each_budget_and_year_of_the_demo_household()
    {
        var today = new DateOnly(2036, 12, 15);
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        Household.Fill(_host.Folder, today, "Development");
        _host.Time = new FakeTimeProvider(new DateTimeOffset(today, new TimeOnly(12, 0), TimeSpan.Zero));
        var browser = _host.CreateBrowser();
        await TemporaryHost.Submit(browser, "/aanmelden", "/aanmelden", ("nep", ""));
        var lines = Store.Lines();
        var car = lines.First(line => line.Name == "Car insurance").Id;
        var roof = lines.First(line => line.Kind == LineKind.Reserve && line.Owner == BudgetView.Joint).Id;
        var gym = lines.First(line => line.Name == "Gym").Id;
        Store.ChangeAmount(car, new AmountVersion(30, Rhythm.EveryWeeks(4), new DateOnly(2036, 3, 1)), null, User);
        Store.ChangeAmount(car, new AmountVersion(17, Rhythm.EveryWeeks(1), new DateOnly(2037, 1, 1)), null, User);
        Store.ChangeAmount(roof, new AmountVersion(999, Rhythm.Yearly, new DateOnly(2036, 4, 1)), null, User);
        Store.StopLine(gym, new DateOnly(2036, 7, 1), User);
        lines = Store.Lines();
        var changes = Store.Changes();
        var first = DateOnly.FromDateTime(changes.Min(change => change.At).UtcDateTime);
        var added = changes.Where(change => change.Kind == ChangeKind.LineAdded).Select(change => change.LineId!.Value).ToHashSet();

        foreach (var owner in BudgetView.Owners(lines, Store.Incomes()))
        {
            var history = BudgetChanges.Of(lines.Where(line => line.Owner == owner).ToList(), first, added);
            foreach (var (year, end) in new[] { (2036, today), (2037, new DateOnly(2037, 12, 31)) })
            {
                var start = new DateOnly(year - 1, 12, 31);
                var rows = BudgetChanges.Rows(
                    history.Steps.Where(step => step.Date > start && step.Date <= end), _ => null);
                var difference = BudgetView.Of(lines, [], owner, end).All.Total.PerMonth
                    - BudgetView.Of(lines, [], owner, start).All.Total.PerMonth;
                Assert.Equal(Math.Round(difference, 2), Math.Round(rows.Sum(row => row.PerYear) / 12, 2));
            }

            var page = await Page(browser, $"/budget/geschiedenis?van={Uri.EscapeDataString(owner)}");
            var shown = history.PerYearOn(today) - history.PerYearBefore(new DateOnly(2036, 1, 1));
            if (Rows(page).Count > 0)
                Assert.Contains($"<b>{Dutch.Signed(shown / 12)}</b>", page);
        }
    }

    private async Task<HttpClient> SignedInWithTwoYears()
    {
        var water = Add("Water", 20);
        var paper = Add("Krant", 30);
        var roof = Store.AddLine(new NewLine(BudgetView.Joint, "Wonen", "Roof", null, LineKind.Reserve,
            new AmountVersion(1200, Rhythm.Yearly, null)), User);
        NextDay();
        Store.ChangeAmount(roof, new AmountVersion(2400, Rhythm.Yearly, new DateOnly(2036, 8, 1)), null, User);
        Change(water, 25, new(2036, 9, 1));
        Change(paper, 40, new(2037, 3, 1));
        Change(water, 30, new(2038, 1, 1));
        var balances = _host.Services.GetRequiredService<BalanceStore>();
        balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart> { [roof] = new(new DateOnly(2036, 10, 1), 2400m) },
            new Dictionary<long, int?>()), balances.Revision);
        Clock.SetUtcNow(new DateTimeOffset(2037, 12, 15, 12, 0, 0, TimeSpan.Zero));
        return await SignedIn();
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(string name, decimal amount) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", name, null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private long AddPart(string part, decimal amount) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", "Local taxes", part, LineKind.Bill,
            new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private static void AssertPart(string html, string part, int was, int now, int perMonth, long id)
    {
        Assert.Contains($"<span class=\"nm\">{part}<small", html);
        Assert.Contains($"<span class=\"n was\">€ {was}<small>,00</small>", html);
        Assert.Contains($"<span class=\"n is\">€ {now}<small>,00</small>", html);
        Assert.Contains($"<span class=\"n\">+ € {perMonth}<small>,00</small></span>", html);
        Assert.Contains($"href=\"/budget/regel/{id}\"", html);
    }

    private void Change(long id, decimal amount, DateOnly from) => Store.ChangeAmount(
        id, new AmountVersion(amount, Rhythm.Monthly, from), "Premie", User);

    private FakeTimeProvider Clock => (FakeTimeProvider)_host.Time!;

    private void NextDay() => Clock.Advance(TimeSpan.FromDays(1));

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

    private static string Name(string row) => Regex.Match(row, "<span class=\"nm\">([^<]*)<small>").Groups[1].Value;

    [GeneratedRegex("<details class=\"change\">.*?</details>", RegexOptions.Singleline)]
    private static partial Regex Row();
}
