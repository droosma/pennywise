using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Host.Pages.Scenarios;

namespace Pennywise.Host.Tests;

public sealed partial class ScenarioResultPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private static readonly DateOnly January = new(2027, 1, 1);

    private readonly TemporaryHost _host = new();

    public ScenarioResultPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private ScenarioStore Store => _host.Services.GetRequiredService<ScenarioStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task The_sentence_the_table_and_the_line_come_from_one_runway()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 2000m);
        var id = Scenario(10000m, 4000m, Income("Sam", 500m));

        var page = await Page(browser, id);

        var scenario = Stored(id);
        var runway = Runways.Make(January, scenario.Incomes, [], scenario.Savings, Budget.Lines(), []);
        Assert.Contains("the savings are used up in May 2027, after 4 months.", page);
        Assert.Equal(new DateOnly(2027, 5, 1), runway.RunsOutIn);
        var rows = Rows(page);
        Assert.Equal(Runways.Horizon, rows.Count);
        Assert.Equal("2027-05", rows.First(row => row.Below).Month);
        Assert.Equal(runway.Months.Select(month => Dutch.Euro(month.Left)), rows.Select(row => row.Left));
        var chart = SavingsChart.Of(runway, scenario.Savings);
        Assert.Contains($"points=\"{chart.Savings}\"", page);
        Assert.Contains($"class=\"keep\" x1=\"0\" y1=\"{chart.Keep}\"", page);
        Assert.Contains("Must not be touched: € 4.000,00", page);
        Assert.Contains("Interest on the savings.", page);
    }

    [Fact]
    public async Task Amounts_that_do_not_add_up_in_cents_get_one_line_below_both_scenarios()
    {
        var browser = await SignedIn();
        foreach (var name in new[] { "Insurance", "Tax", "Service" })
            Budget.AddLine(new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Yearly, null)), User);
        var id = Scenario(1000m, 0m);
        var other = Store.Add("Other", January, User);

        var page = await Page(browser, id, $"?met={other}");

        Assert.Equal(["€ 25,00", "€ 25,00"], Summary(page, "Home"));
        Assert.DoesNotContain("Rounding difference", page);
        Assert.DoesNotContain("a fault in Pennywise", page);
        Assert.Single(Regex.Matches(page, "Rows are rounded to the cent, the total is exact."));
    }

    [Fact]
    public async Task No_savings_and_a_shortage_is_said_from_the_first_month()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        var id = Scenario(0m, 0m);

        var page = await Page(browser, id);

        Assert.Contains("there is a shortage from the first month, January 2027.", page);
        Assert.Equal("2027-01", Rows(page).First(row => row.Below).Month);
    }

    [Fact]
    public async Task Savings_below_the_amount_to_keep_with_money_left_are_not_called_a_shortage()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 2000m);
        var id = Scenario(1000m, 5000m, Income("Sam", 4000m));

        var page = await Page(browser, id);

        Assert.Contains("the savings are below the amount that must not be touched from the first month, January 2027.", page);
        Assert.DoesNotContain("there is a shortage", page);
    }

    [Fact]
    public async Task Savings_that_last_are_said_to_last()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        var id = Scenario(100000m, 0m, Income("Sam", 1000m));

        var page = await Page(browser, id);

        Assert.Contains("the savings do not run out within 5 years.", page);
        Assert.DoesNotContain(Rows(page), row => row.Below);
    }

    [Fact]
    public async Task A_scenario_without_a_change_shows_the_costs_of_the_budget_page()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        Add("Home", "Power", 100m);
        Add("Hobby", "Club", 30m);
        var id = Scenario(0m, 0m);

        var page = await Page(browser, id);
        var budget = WebUtility.HtmlDecode(await browser.GetStringAsync("/budget?van=joint"));

        Assert.Equal(["€ 1.000,00", "€ 1.000,00"], Summary(page, "Home"));
        Assert.Equal(["€ 30,00", "€ 30,00"], Summary(page, "Hobby"));
        Assert.Equal(["€ 1.030,00", "€ 1.030,00"], Row(page, "Costs"));
        var shown = Tags().Replace(budget, "");
        Assert.Contains("€ 1.000,00", shown);
        Assert.Contains("€ 1.030,00", shown);
    }

    [Fact]
    public async Task Each_phase_has_its_income_and_shares_and_a_person_without_income_has_a_share_of_nothing()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        Budget.AddIncome(new Income("Sam", 3000m, null), User);
        Budget.AddIncome(new Income("Robin", 1000m, null), User);
        var id = Scenario(5000m, 0m,
            new IncomePeriod("Sam", "Salary", 3000m, January, new DateOnly(2027, 3, 31)),
            Income("Robin", 1000m));

        var page = await Page(browser, id);

        Assert.Contains("January up to and including March 2027", page);
        Assert.Contains("April 2027 and later", page);
        var later = page[page.IndexOf($"id=\"s{id}-phase-1\"", StringComparison.Ordinal)..];
        Assert.Equal(["€ 3.000,00", "€ 0,00"], Row(later, "Income of <bdi>Sam</bdi>"));
        Assert.Equal(["€ 675,00", "75%", "€ 0,00", "0%"], Share(later, "Sam"));
        Assert.Equal(["€ 225,00", "25%", "€ 900,00", "100%"], Share(later, "Robin"));
    }

    [Fact]
    public async Task Nobody_with_an_income_leaves_the_joint_costs_undivided()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        Budget.AddIncome(new Income("Sam", 3000m, null), User);
        var id = Scenario(5000m, 0m);

        var page = await Page(browser, id);

        Assert.Contains("Nobody has an income in this period, so the joint costs cannot be divided.", page);
    }

    [Fact]
    public async Task The_largest_cuts_come_first_with_the_months_they_add()
    {
        var browser = await SignedIn();
        var club = Add("Hobby", "Club", 100m);
        var fund = Add("Savings", "Holiday fund", 500m, LineKind.Saving);
        Add("Home", "Rent", 900m);
        var id = Scenario(10000m, 0m);
        Store.Save(Stored(id) with { Cuts = [new Cut(club, CutKind.Stops, null, January)] }, User);

        var page = await Page(browser, id);
        var cuts = page[page.IndexOf("The largest cuts first", StringComparison.Ordinal)..page.IndexOf("The savings</h3>", StringComparison.Ordinal)];

        Assert.True(cuts.IndexOf($"#line-{fund}", StringComparison.Ordinal) < cuts.IndexOf($"#line-{club}", StringComparison.Ordinal));
        Assert.Equal(["€ 500,00", "€ 100,00"], Amount().Matches(Tags().Replace(cuts, "")).Select(match => match.Value));
        Assert.Contains("4 months longer", cuts);
        Assert.Contains("1 month longer", cuts);
    }

    [Fact]
    public async Task A_cut_of_a_personal_line_says_whose_it_is()
    {
        var browser = await SignedIn();
        var joint = Add("Hobby", "Club", 100m);
        var own = Budget.AddLine(new NewLine("Sam", "Hobby", "Club", null, LineKind.Bill,
            new AmountVersion(50m, Rhythm.Monthly, null)), User);
        var id = Scenario(1000m, 0m);
        Store.Save(Stored(id) with
        {
            Cuts = [new Cut(joint, CutKind.Stops, null, January), new Cut(own, CutKind.Stops, null, January)],
        }, User);

        var page = await Page(browser, id);

        Assert.Contains($"#line-{own}\">Club</a><small><bdi>Sam</bdi></small>", page);
        Assert.Contains($"#line-{joint}\">Club</a></span>", page);
    }

    [Theory]
    [InlineData(100000, "does not run out either way")]
    [InlineData(10000, "no longer runs out")]
    public async Task A_cut_says_when_the_savings_last_with_it(int savings, string expected)
    {
        var browser = await SignedIn();
        Add("Savings", "Holiday fund", 500m, LineKind.Saving);
        Add("Home", "Rent", 900m);
        var id = Scenario(savings, 0m, Income("Sam", 1000m));

        var page = await Page(browser, id);

        Assert.Contains($"<span class=\"n\">{expected}</span>", page);
    }

    [Fact]
    public async Task A_cut_that_saves_nothing_is_not_listed_when_the_savings_last()
    {
        var browser = await SignedIn();
        var fund = Add("Savings", "Holiday fund", 500m, LineKind.Saving);
        Budget.StopLine(fund, January, User);
        var id = Scenario(100000m, 0m, Income("Sam", 1000m));

        var page = await Page(browser, id);

        Assert.Contains("Nothing is cut in this scenario.", page);
    }

    [Fact]
    public async Task A_reserve_that_is_already_set_aside_is_explained()
    {
        var browser = await SignedIn();
        var repairs = Budget.AddLine(new NewLine("joint", "Home", "Repairs", null, LineKind.Reserve,
            new AmountVersion(100m, Rhythm.Monthly, null)), User);
        var id = Scenario(0m, 0m);
        var before = await Page(browser, id);

        var balances = _host.Services.GetRequiredService<BalanceStore>();
        balances.Save(new PotSettings(balances.Buffer, new Dictionary<long, ReserveStart>
        {
            [repairs] = new(new DateOnly(2020, 1, 1), 1200m),
        }, new Dictionary<long, int?>()), balances.Revision);
        var after = await Page(browser, id);

        Assert.DoesNotContain("already set aside", before);
        Assert.Contains("already set aside", after);
        Assert.Equal(["€ 0,00", "€ 100,00"], Summary(after, "Home"));
    }

    [Fact]
    public async Task A_second_scenario_stands_in_the_next_column()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        var id = Scenario(900m, 0m);
        var other = Store.Add("Less", January, User);

        var alone = await Page(browser, id);
        var both = await Page(browser, id, $"?met={other}");
        var gone = await Page(browser, id, "?met=99");

        Assert.Single(Articles().Matches(alone));
        Assert.Equal([$"s{id}", $"s{other}"], Articles().Matches(both).Select(match => match.Groups[1].Value));
        Assert.Contains("<div class=\"compare\">", both);
        Assert.Contains("This scenario does not exist any more.", gone);
    }

    [Fact]
    public async Task The_scenario_pages_link_to_the_result_and_a_gone_scenario_says_so()
    {
        var browser = await SignedIn();
        var id = Scenario(0m, 0m);

        var list = await browser.GetStringAsync("/scenarios");
        var edit = await browser.GetStringAsync($"/scenarios/{id}");
        var costs = await browser.GetStringAsync($"/scenarios/{id}/kosten");
        var gone = await browser.GetAsync("/scenarios/99/uitkomst");
        var back = await browser.GetStringAsync(gone.Headers.Location);

        Assert.All([list, edit, costs], page => Assert.Contains($"href=\"/scenarios/{id}/uitkomst\"", page));
        Assert.Contains("This scenario does not exist any more.", back);
    }

    private long Add(string group, string name, decimal amount, LineKind kind = LineKind.Bill) =>
        Budget.AddLine(new NewLine("joint", group, name, null, kind, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private static IncomePeriod Income(string owner, decimal amount) => new(owner, "Salary", amount, January, null);

    private long Scenario(decimal savings, decimal keep, params IncomePeriod[] incomes)
    {
        var id = Store.Add("Job loss", January, User);
        Store.Save(Stored(id) with { Savings = new Savings(savings, keep), Incomes = incomes }, User);
        return id;
    }

    private Scenario Stored(long id) => Store.All().Single(scenario => scenario.Id == id);

    private static async Task<string> Page(HttpClient browser, long id, string query = "")
    {
        var response = await browser.GetAsync($"/scenarios/{id}/uitkomst{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
    }

    private static List<(string Month, bool Below, string Left)> Rows(string page) => MonthRow().Matches(page)
        .Select(match => (match.Groups["month"].Value, match.Groups["below"].Value.Length > 0,
            Amount().Matches(Tags().Replace(match.Groups["cells"].Value, "")).Last().Value))
        .ToList();

    private static string[] Summary(string page, string group) =>
        Amounts(page, $"<span class=\"name\">{group}</span>", "</summary>");

    private static string[] Row(string page, string name) => Amounts(page, $"<span class=\"name\">{name}</span>", "</div>");

    private static string[] Share(string page, string person)
    {
        var shares = page[page.IndexOf("Share in the joint costs", StringComparison.Ordinal)..];
        var row = Between(shares, $"<bdi>{person}</bdi></span>", "</div>");
        return ShareValue().Matches(Tags().Replace(row, " ").Replace(" ,", ",")).Select(match => match.Value).ToArray();
    }

    private static string[] Amounts(string page, string start, string end) =>
        Amount().Matches(Tags().Replace(Between(page, start, end), "")).Select(match => match.Value).ToArray();

    private static string Between(string page, string start, string end)
    {
        var from = page.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        return page[(from + start.Length)..page.IndexOf(end, from + start.Length, StringComparison.Ordinal)];
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex("<div class=\"r ?(?<below>below)?\" data-month=\"(?<month>[0-9-]+)\">(?<cells>.*?)</div>", RegexOptions.Singleline)]
    private static partial Regex MonthRow();

    [GeneratedRegex("<article class=\"result\" id=\"([^\"]+)\"")]
    private static partial Regex Articles();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex("-?€ [0-9.]+,[0-9]{2}")]
    private static partial Regex Amount();

    [GeneratedRegex("€ [0-9.]+,[0-9]{2}|[0-9,]+%")]
    private static partial Regex ShareValue();
}
