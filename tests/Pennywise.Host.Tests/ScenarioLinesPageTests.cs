using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class ScenarioLinesPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private static readonly DateOnly January = new(2027, 1, 1);

    private readonly TemporaryHost _host = new();

    public ScenarioLinesPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private ScenarioStore Store => _host.Services.GetRequiredService<ScenarioStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task The_budget_is_shown_with_every_line_staying_and_saving_lines_going()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var fund = Add("Savings", "Holiday fund", 200m, LineKind.Saving);
        Add("Hobby", "Club", 30m, owner: "Kim");
        var id = Store.Add("Job loss", January, User);

        var page = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));

        Assert.Contains("Saving lines start as “Can go”.", page);
        Assert.Contains("<bdi>Joint</bdi>", page);
        Assert.Contains("<bdi>Kim</bdi>", page);
        Assert.Contains("value=\"MustStay\" checked", Line(page, rent));
        Assert.Contains("value=\"Stops\" checked", Line(page, fund));
        Assert.Contains("value=\"2027-01\"", Line(page, rent));
        Assert.DoesNotContain("· new", page);
        AssertTotal(page, id);
        Assert.Equal(["€ 1.130,00", "€ 930,00", "-€ 200,00"], Total(page));
    }

    [Fact]
    public async Task A_choice_for_one_line_changes_only_its_own_total_its_group_and_the_total()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var power = Add("Home", "Power", 100m);
        var club = Add("Hobby", "Club", 30m);
        var id = Store.Add("Job loss", January, User);
        var before = BudgetRows();

        var response = await Post(browser, id,
            Fields((rent, "MustStay", "", "2027-01"), (power, "Cheaper", "60", "2027-01"), (club, "MustStay", "", "2027-01")));
        var page = await Read(await browser.GetAsync(response.Headers.Location));

        Assert.Equal(["€ 100,00", "€ 60,00", "-€ 40,00"], Amounts(Line(page, power)));
        Assert.Equal(["€ 900,00", "€ 900,00", "€ 0,00"], Amounts(Line(page, rent)));
        Assert.Equal(["€ 1.000,00", "€ 960,00", "-€ 40,00"], Group(page, "joint/Home"));
        Assert.Equal(["€ 30,00", "€ 30,00", "€ 0,00"], Group(page, "joint/Hobby"));
        Assert.Equal(["€ 1.030,00", "€ 990,00", "-€ 40,00"], Total(page));
        AssertTotal(page, id);
        Assert.Contains("<p>Saved. Per month in January 2027:</p>", page);
        Assert.Contains("<bdi>In the scenario</bdi></span><span class=\"n\">€ 990,00</span>", page);
        Assert.Contains("<bdi>Now</bdi></span><span class=\"n\">€ 1.030,00</span>", page);
        Assert.Equal(new Cut(power, CutKind.Cheaper, 60m, January), Scenario(id).Cuts.Single(cut => cut.LineId == power));
        Assert.Equal(before, BudgetRows());
    }

    [Fact]
    public async Task A_cut_from_a_later_month_is_counted_in_that_month()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var id = Store.Add("Job loss", January, User);

        var response = await Post(browser, id, Fields((rent, "Stops", "", "2027-04")));
        var page = await Read(await browser.GetAsync(response.Headers.Location));

        Assert.Contains("Amounts per month in April 2027, when all choices count.", page);
        Assert.Equal(["€ 900,00", "€ 0,00", "-€ 900,00"], Total(page));
    }

    [Theory]
    [InlineData("Cheaper", "", "2027-01", "Enter an amount.")]
    [InlineData("Cheaper", "12,3,4", "2027-01", "This is not an amount.")]
    [InlineData("Cheaper", "-5", "2027-01", "An amount cannot be below zero.")]
    [InlineData("MustStay", "50", "2027-01", "Choose “Can be cheaper” to use this amount, or empty the field.")]
    [InlineData("Stops", "", "2026-12", "The scenario starts in January 2027. Choose that month or a later one.")]
    [InlineData("Stops", "", "soon", "Enter a month as year-month")]
    public async Task A_wrong_choice_is_refused_at_the_line(string kind, string amount, string from, string message)
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var club = Add("Hobby", "Club", 30m);
        var id = Store.Add("Job loss", January, User);

        var page = await Read(await Post(browser, id, Fields((rent, kind, amount, from), (club, "Stops", "", "2027-01"))));

        Assert.Contains(message, Line(page, rent));
        Assert.DoesNotContain("class=\"error\"", Line(page, club));
        Assert.Contains("data-group=\"joint/Home\" open", page);
        Assert.Contains($"value=\"{kind}\" checked", Line(page, rent));
        Assert.Contains("Nothing is saved.", page);
        Assert.Contains("Your changes are not saved.", page);
        Assert.Empty(Scenario(id).Cuts);
    }

    [Fact]
    public async Task A_group_button_makes_only_the_lines_of_its_group_go_and_saves_nothing_yet()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var power = Add("Home", "Power", 100m);
        var club = Add("Hobby", "Club", 30m);
        var mine = Add("Home", "Tools", 10m, owner: "Kim");
        var id = Store.Add("Job loss", January, User);

        var page = await Read(await Post(browser, id,
        [
            .. Fields((rent, "MustStay", "", "2027-01"), (power, "Cheaper", "60", "2027-01"),
                (club, "MustStay", "", "2027-01"), (mine, "MustStay", "", "2027-01")),
            ("group", $"{rent}"),
        ]));

        Assert.Contains("value=\"Stops\" checked", Line(page, rent));
        Assert.Contains("value=\"Stops\" checked", Line(page, power));
        Assert.Contains("value=\"MustStay\" checked", Line(page, club));
        Assert.Contains("value=\"MustStay\" checked", Line(page, mine));
        Assert.Equal(["€ 1.040,00", "€ 40,00", "-€ 1.000,00"], Total(page));
        Assert.Contains("data-group=\"joint/Home\" open", page);
        Assert.Contains("<span class=\"state\">Not saved</span>", page);
        Assert.Empty(Scenario(id).Cuts);
    }

    [Fact]
    public async Task A_line_added_to_the_budget_after_the_choices_stays_and_is_called_new()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var id = Store.Add("Job loss", January, User);
        await Post(browser, id, Fields((rent, "Stops", "", "2027-01")));

        var water = Add("Home", "Water", 20m);
        var page = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));

        Assert.Contains("value=\"MustStay\" checked", Line(page, water));
        Assert.Contains("<small>new</small>", Line(page, water));
        Assert.DoesNotContain(">new<", Line(page, rent));
        Assert.Contains("value=\"Stops\" checked", Line(page, rent));
        Assert.Equal(["€ 920,00", "€ 20,00", "-€ 900,00"], Total(page));
    }

    [Fact]
    public async Task A_yearly_line_is_shown_per_month_with_its_yearly_amount()
    {
        var browser = await SignedIn();
        var insurance = Budget.AddLine(new NewLine("joint", "Home", "Insurance", null, LineKind.Bill,
            new AmountVersion(600m, Rhythm.Yearly, null)), User);
        var id = Store.Add("Job loss", January, User);

        var page = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));

        Assert.Contains("<small>€ 600,00 per year</small>", Line(page, insurance));
        Assert.Equal(["€ 50,00", "€ 50,00", "€ 0,00"], Amounts(Line(page, insurance)));
    }

    [Fact]
    public async Task A_new_start_month_moves_the_choices_that_began_at_the_old_one()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var club = Add("Hobby", "Club", 30m);
        var id = Store.Add("Job loss", January, User);
        await Post(browser, id, Fields((rent, "Stops", "", "2027-01"), (club, "Stops", "", "2027-06")));

        await TemporaryHost.Submit(browser, $"/scenarios/{id}", $"/scenarios/{id}",
            ("Name", "Job loss"), ("Start", "2026-11"), ("Savings", "0"), ("Keep", "0"));

        Assert.Equal([new(2026, 11, 1), new DateOnly(2027, 6, 1)], Scenario(id).Cuts.Select(cut => cut.From));
    }

    [Fact]
    public async Task A_line_that_stops_by_the_end_of_the_start_month_is_left_out_and_keeps_its_choice()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var gym = Add("Hobby", "Gym", 40m);
        var club = Add("Hobby", "Club", 30m);
        var id = Store.Add("Job loss", January, User);
        await Post(browser, id, Fields((rent, "MustStay", "", "2027-01"), (gym, "Stops", "", "2027-01"), (club, "MustStay", "", "2027-01")));
        Budget.StopLine(gym, new DateOnly(2027, 1, 31), User);
        Budget.StopLine(club, new DateOnly(2027, 2, 1), User);

        var page = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));
        var response = await Post(browser, id, Fields((rent, "Stops", "", "2027-01"), (club, "MustStay", "", "2027-01")));

        Assert.DoesNotContain($"id=\"line-{gym}\"", page);
        Assert.Contains("<small>stops 1 February 2027</small>", Line(page, club));
        Assert.Equal(["€ 930,00", "€ 930,00", "€ 0,00"], Total(page));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(new Cut(gym, CutKind.Stops, null, January), Scenario(id).Cuts.Single(cut => cut.LineId == gym));
    }

    [Fact]
    public async Task Amounts_that_do_not_add_up_in_cents_get_one_line_below_the_table()
    {
        var browser = await SignedIn();
        var home = new[] { AddYearly("Home", "Insurance"), AddYearly("Home", "Tax"), AddYearly("Home", "Service") };
        AddYearly("Hobby", "Club");
        AddYearly("Travel", "Pass");
        var id = Store.Add("Job loss", January, User);

        var page = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));

        Assert.All(home, line => Assert.Equal(["€ 8,33", "€ 8,33", "€ 0,00"], Amounts(Line(page, line))));
        Assert.Equal(["€ 25,00", "€ 25,00", "€ 0,00"], Group(page, "joint/Home"));
        Assert.Equal(["€ 8,33", "€ 8,33", "€ 0,00"], Group(page, "joint/Hobby"));
        Assert.Equal(["€ 8,33", "€ 8,33", "€ 0,00"], Group(page, "joint/Travel"));
        Assert.DoesNotContain("Rounding difference", page);
        Assert.Contains("</form>", page[..page.IndexOf("Rows are rounded to the cent, the total is exact.", StringComparison.Ordinal)]);
        Assert.Single(Regex.Matches(page, "Rows are rounded"));
        Assert.Equal(["€ 41,67", "€ 41,67", "€ 0,00"], Total(page));
    }

    [Fact]
    public async Task A_start_month_moved_past_a_later_choice_shows_the_start_and_can_be_saved()
    {
        var browser = await SignedIn();
        var rent = Add("Home", "Rent", 900m);
        var id = Store.Add("Job loss", January, User);
        await Post(browser, id, Fields((rent, "Stops", "", "2027-02")));
        await TemporaryHost.Submit(browser, $"/scenarios/{id}", $"/scenarios/{id}",
            ("Name", "Job loss"), ("Start", "2027-03"), ("Savings", "0"), ("Keep", "0"));

        var page = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));
        var response = await Post(browser, id, Fields((rent, "Stops", "", "2027-03")));

        Assert.Contains("value=\"2027-03\"", Line(page, rent));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(new DateOnly(2027, 3, 1), Scenario(id).Cuts.Single().From);
    }

    [Fact]
    public async Task A_budget_of_many_lines_is_saved_in_one_time()
    {
        var browser = await SignedIn();
        var lines = Enumerable.Range(1, 300).Select(number => Add("Home", $"Line {number}", 1m)).ToList();
        var id = Store.Add("Job loss", January, User);

        var response = await Post(browser, id,
            Fields(lines.Select(line => (line, "Stops", "", "2027-01")).ToArray()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(300, Scenario(id).Cuts.Count);
    }

    [Fact]
    public async Task The_scenario_links_to_its_costs_and_a_gone_scenario_says_so()
    {
        var browser = await SignedIn();
        var id = Store.Add("Job loss", January, User);

        var edit = await Read(await browser.GetAsync($"/scenarios/{id}"));
        var empty = await Read(await browser.GetAsync($"/scenarios/{id}/kosten"));
        var gone = await browser.GetAsync("/scenarios/99/kosten");
        var list = await Read(await browser.GetAsync(gone.Headers.Location));

        Assert.Contains($"href=\"/scenarios/{id}/kosten\"", edit);
        Assert.Contains("There are no budget lines for this scenario yet.", empty);
        Assert.Contains("This scenario does not exist any more.", list);
    }

    [Fact]
    public async Task A_form_without_the_antiforgery_token_saves_nothing()
    {
        var browser = await SignedIn();
        Add("Home", "Rent", 900m);
        var id = Store.Add("Job loss", January, User);

        var response = await browser.PostAsync($"/scenarios/{id}/kosten",
            new FormUrlEncodedContent(new Dictionary<string, string>()));
        var page = await Read(await browser.GetAsync(response.Headers.Location));

        Assert.Contains("The page had expired, so", page);
        Assert.Empty(Scenario(id).Cuts);
    }

    private long Add(string group, string name, decimal amount, LineKind kind = LineKind.Bill, string owner = "joint") =>
        Budget.AddLine(new NewLine(owner, group, name, null, kind, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private long AddYearly(string group, string name) => Budget.AddLine(
        new NewLine("joint", group, name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Yearly, null)), User);

    private Scenario Scenario(long id) => Store.All().Single(scenario => scenario.Id == id);

    private string BudgetRows() => string.Join('\n',
        Budget.Lines().Select(line => $"{line with { Versions = [] }} {string.Join(';', line.Versions)}")
            .Concat(Budget.Changes().Select(change => $"{change}"))
            .Concat(Budget.Incomes().Select(income => $"{income}")));

    private void AssertTotal(string page, long id)
    {
        var costs = ScenarioCosts.In(January, Budget.Lines(), Scenario(id).Cuts);
        Assert.Equal([Dutch.Euro(costs.Sum(line => line.Now)), Dutch.Euro(costs.Sum(line => line.Then))], Total(page).Take(2));
    }

    private static string[] Total(string page) => Amounts(Between(page, "id=\"total\">", "</div>"));

    private static string[] Group(string page, string key) => Amounts(Between(page, $"data-group=\"{key}\"", "</summary>"));

    private static string Line(string page, long id) =>
        Between(page, $"id=\"line-{id}\">", "<div class=\"choice\"", "</details>");

    private static string Between(string page, string start, params string[] ends)
    {
        var from = page.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        var to = ends.Select(end => page.IndexOf(end, from + start.Length, StringComparison.Ordinal))
            .Where(index => index >= 0)
            .Min();
        return page[from..to];
    }

    private static string[] Amounts(string html) => Amount()
        .Matches(Tags().Replace(html[html.IndexOf("<span class=\"n\">", StringComparison.Ordinal)..], ""))
        .Take(3).Select(match => match.Value).ToArray();

    private static (string, string)[] Fields(params (long Line, string Kind, string Amount, string From)[] rows) => rows
        .SelectMany((row, i) => new[]
        {
            ($"Rows[{i}].Line", $"{row.Line}"), ($"Rows[{i}].Kind", row.Kind),
            ($"Rows[{i}].Amount", row.Amount), ($"Rows[{i}].From", row.From),
        })
        .ToArray();

    private static Task<HttpResponseMessage> Post(HttpClient browser, long id, (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, $"/scenarios/{id}/kosten", $"/scenarios/{id}/kosten", fields);

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex("-?€ [0-9.]+,[0-9]{2}")]
    private static partial Regex Amount();
}
