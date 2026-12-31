using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class RowEditTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private static readonly DateOnly January = new(2027, 1, 1);

    private readonly Clock _clock = new();
    private readonly TemporaryHost _host = new();

    public RowEditTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task One_form_and_one_request_change_an_amount_and_come_back_to_the_open_group()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();

        var response = await Save(browser, kim, ("Amount", "2.064,00"), ("open", "Home"));

        var location = response.Headers.Location!.ToString();
        Assert.StartsWith("/budget?van=joint&open=Home&open=People&melding=", location);
        Assert.EndsWith($"#regel-{kim}", location);
        var page = await Page(browser, location);
        Assert.Contains("<details data-group=\"People\" open=\"open\">", page);
        Assert.Equal((2064m, 2064m), (Amount(kim), Amount(sam)));
        Assert.Equal(1986m, Store.Lines().Single(line => line.Id == kim).On(January.AddDays(-1))!.Amount);
        Assert.Equal(
            "Saved: Health insurance, Kim and Sam € 1.986,00 → € 2.064,00 per year From 1 January 2027 " +
            "Joint: € 344,00 per month € 13,00 more See January 2027 Undo", Message(page));
    }

    [Fact]
    public async Task The_other_person_is_offered_with_the_tick_on_and_without_it_only_one_changes()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();

        var row = await Row(browser, kim);
        await Save(browser, kim, ("Amount", "2000"), ("Also", ""));

        Assert.Contains($"name=\"Also\" value=\"{sam}\" checked=\"checked\"> Same for Sam, now also € 1.986,00", row);
        Assert.Contains("name=\"From\" value=\"2027-01-01\"", row);
        Assert.Contains($"href=\"/budget/regel/{kim}\">Stop, note, history</a>", row);
        Assert.Equal((2000m, 1986m), (Amount(kim), Amount(sam)));
        Assert.DoesNotContain("name=\"Also\"", await Row(browser, sam));
        await Save(browser, sam, ("Amount", "2000"));
        Assert.Contains($"name=\"Also\" value=\"{sam}\"> Same for Sam", await Row(browser, kim));
    }

    [Fact]
    public async Task An_offered_line_is_named_with_the_amount_that_is_on_the_screen()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        await Save(browser, kim, ("Amount", "2064"));

        var row = await Row(browser, kim);

        Assert.Contains("name=\"Amount\" inputmode=\"decimal\" autocomplete=\"off\" value=\"2064,00\"", row);
        Assert.Contains($"value=\"{sam}\" checked=\"checked\"> Same for Sam, now also € 1.986,00", row);
    }

    [Fact]
    public async Task A_line_with_another_amount_is_not_offered()
    {
        var browser = await SignedIn();
        var kim = Add("Health insurance", "Kim", 165);
        Add("Health insurance", "Sam", 165.01m);

        Assert.DoesNotContain("name=\"Also\"", await Row(browser, kim));
    }

    [Fact]
    public async Task The_same_amount_by_coincidence_is_offered_without_a_tick_and_Enter_leaves_it()
    {
        var browser = await SignedIn();
        var pest = Add("Pest control", null, 200);
        var coffee = Add("Coffee machine", null, 200);

        var row = await Row(browser, pest);
        await Save(browser, pest, ("Amount", "210"));

        Assert.Contains($"name=\"Also\" value=\"{coffee}\"> Coffee machine", row);
        Assert.Contains("<span>€ 200,00 now</span>", row);
        Assert.Equal((210m, 200m), (Amount(pest), Amount(coffee)));
    }

    [Fact]
    public async Task More_than_six_other_lines_are_folded()
    {
        var browser = await SignedIn();
        var first = Add("A", null, 5);
        for (var index = 0; index < 7; index++)
            Add($"B{index}", null, 5);

        var row = await Row(browser, first);

        Assert.Contains("<details class=\"others\">", row);
        Assert.Contains("Also change 7 other lines, all € 5,00 now", row);
    }

    [Fact]
    public async Task Lines_that_changed_together_are_all_ticked_the_next_time()
    {
        var browser = await SignedIn();
        var kim = Add("Kim", null, 65);
        var robin = Add("Robin", null, 65);
        var alex = Add("Alex", null, 65);
        await Save(browser, kim, ("Amount", "70"), ("Also", $"{robin},{alex}"));

        var row = await Row(browser, robin);

        Assert.Contains($"name=\"Also\" value=\"{kim}\" checked=\"checked\">", row);
        Assert.Contains($"name=\"Also\" value=\"{alex}\" checked=\"checked\">", row);
        Assert.Contains("all € 65,00 now", row);
    }

    [Fact]
    public async Task A_change_of_the_second_line_in_between_saves_neither()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        var fields = await Fields(browser, kim);
        Store.ChangeAmount(sam, new AmountVersion(1990, Rhythm.Yearly, January.AddMonths(3)), null, User);
        var changes = Store.Changes().Count;

        var page = await Html(await Post(browser, kim, With(fields, ("Amount", "2064"))));

        Assert.Contains("Sam changed Health insurance, Sam while you were busy. Nothing is saved.", page);
        Assert.Contains("You entered this amount: “2064”.", page);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal((1986m, 1986m), (Amount(kim), Amount(sam)));
    }

    [Fact]
    public async Task Undo_gives_the_old_amounts_back_and_the_history_keeps_both()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        var saved = await Page(browser, (await Save(browser, kim, ("Amount", "2064"))).Headers.Location!.ToString());

        var response = await Undo(browser, saved);
        var page = await Page(browser, response.Headers.Location!.ToString());

        Assert.Equal((1986m, 1986m), (Amount(kim), Amount(sam)));
        Assert.All(Store.Changes().Where(change => change.LineId is not null).GroupBy(change => change.LineId), rows => Assert.Equal(3, rows.Count()));
        Assert.StartsWith("Undone: Health insurance, Kim and Sam € 2.064,00 → € 1.986,00 per year", Message(page));
    }

    [Fact]
    public async Task Undo_after_another_change_is_refused_with_the_reason()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        var saved = await Page(browser, (await Save(browser, kim, ("Amount", "2064"))).Headers.Location!.ToString());
        Store.ChangeAmount(sam, new AmountVersion(2100, Rhythm.Yearly, January), null, User);
        var changes = Store.Changes().Count;

        var page = await Html(await Undo(browser, saved));

        Assert.Contains("Sam changed Health insurance, Sam after this save. Nothing is undone.", page);
        Assert.Contains("→ € 2.100,00 per year", page);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal((2064m, 2100m), (Amount(kim), Amount(sam)));
    }

    [Theory]
    [InlineData("Amount", "abc", "This is not an amount.")]
    [InlineData("Every", "0", "Enter a whole number from 1 to 50.")]
    [InlineData("From", "1-1-2027", "Enter a valid date.")]
    public async Task A_wrong_field_opens_the_row_again_with_what_was_typed_and_the_message_at_the_field(
        string field, string value, string message)
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        var changes = Store.Changes().Count;

        var response = await Save(browser, kim, (field, value), ("Also", ""));
        var row = Block(await Html(response), kim);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("open=\"open\"", row);
        Assert.Matches($"name=\"{field}\"[^>]*value=\"{value}\" aria-invalid=\"true\" autofocus=\"autofocus\"><span class=\"error\">{Regex.Escape(message)}", row);
        Assert.Contains($"name=\"Also\" value=\"{sam}\"> Same for Sam", row);
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task A_ticked_line_with_another_amount_on_the_chosen_date_saves_nothing()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        Store.ChangeAmount(sam, new AmountVersion(1990, Rhythm.Yearly, January.AddMonths(3)), null, User);
        var changes = Store.Changes().Count;

        var page = await Html(await Save(browser, kim, ("Amount", "2064"), ("From", "2027-05-01")));

        Assert.Contains(
            "On 1 May 2027, Health insurance, Sam cannot change with this line: it is not the same on that date. Nothing is saved.", page);
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task The_same_amount_says_that_nothing_changed()
    {
        var browser = await SignedIn();
        var (kim, _) = Insurance();
        var changes = Store.Changes().Count;

        var response = await Save(browser, kim);

        Assert.Equal("Saved. Nothing changed.", Message(await Page(browser, response.Headers.Location!.ToString())));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Theory]
    [InlineData(10, "2026-11-01")]
    [InlineData(11, "2027-01-01")]
    [InlineData(12, "2027-01-01")]
    public async Task A_change_counts_from_next_month_and_at_the_end_of_the_year_from_January(int month, string from)
    {
        var browser = await SignedIn();
        _clock.Fixed = new DateTimeOffset(2026, month, 10, 12, 0, 0, TimeSpan.Zero);
        var id = Add("Water", null, 20);

        Assert.Contains($"name=\"From\" value=\"{from}\"", await Row(browser, id));
    }

    [Fact]
    public async Task The_address_of_a_line_gives_the_page_with_that_line_open()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();

        var page = await Page(browser, $"/budget?regel={sam}");

        Assert.Contains($"<details class=\"edit\" id=\"regel-{sam}\" open=\"open\">", page);
        Assert.Contains($"<details class=\"edit\" id=\"regel-{kim}\">", page);
        Assert.Contains("<details data-group=\"People\" open=\"open\">", page);
        Assert.Single(Regex.Matches(page, "autofocus="));
    }

    [Fact]
    public async Task A_row_of_a_form_that_expired_saves_nothing()
    {
        var browser = await SignedIn();
        var (kim, _) = Insurance();
        var changes = Store.Changes().Count;

        var response = await browser.PostAsync("/budget", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Line"] = $"{kim}", ["Amount"] = "1" }));

        Assert.Contains("The page had expired, so nothing is saved.",
            await Page(browser, response.Headers.Location!.ToString()));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task The_link_of_the_other_reading_opens_the_row_with_that_amount_and_the_same_date()
    {
        var browser = await SignedIn();
        var (kim, _) = Insurance();
        var saved = await Page(browser,
            (await Save(browser, kim, ("Amount", "2.064"), ("From", "2027-03-01"))).Headers.Location!.ToString());

        var link = Regex.Match(saved, "<a href=\"([^\"]*)\">I meant € 2,06</a>");
        var page = await Page(browser, link.Groups[1].Value);
        var row = Block(page, kim);

        Assert.Contains($"id=\"regel-{kim}\" open=\"open\">", page);
        Assert.Contains("name=\"Amount\" inputmode=\"decimal\" autocomplete=\"off\" value=\"2,06\"", row);
        Assert.Contains("name=\"From\" value=\"2027-03-01\"", row);
    }

    [Theory]
    [InlineData("2026-05-31", "The line starts on 1 June 2026. Choose that date or a later one.")]
    [InlineData("2026-12-20", "The line stops on 20 December 2026. A new amount must start earlier.")]
    public async Task A_date_outside_the_life_of_the_line_is_refused_at_the_field(string from, string message)
    {
        var browser = await SignedIn();
        var id = Store.AddLine(new NewLine(BudgetView.Joint, "People", "Water", null, LineKind.Bill,
            new AmountVersion(20, Rhythm.Monthly, new DateOnly(2026, 6, 1))), User);
        Store.StopLine(id, new DateOnly(2026, 12, 20), User);
        var changes = Store.Changes().Count;

        var row = Block(await Html(await Save(browser, id, ("Amount", "25"), ("From", from))), id);

        Assert.Matches($"name=\"From\" value=\"{from}\" aria-invalid=\"true\" autofocus=\"autofocus\"><span class=\"error\">{Regex.Escape(message)}", row);
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task A_planned_change_of_one_of_the_saved_lines_is_named_in_the_message()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        Store.ChangeAmount(sam, new AmountVersion(2100, Rhythm.Yearly, January.AddMonths(3)), null, User);

        var response = await Save(browser, kim, ("Amount", "2064"));

        Assert.Contains(
            "From 1 January 2027. A planned change takes over on 1 April 2027 for Health insurance, Sam",
            Message(await Page(browser, response.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task Three_lines_saved_at_once_are_counted_and_named()
    {
        var browser = await SignedIn();
        var (water, power, gas) = (Add("Water", null, 20), Add("Power", null, 20), Add("Gas", null, 20));

        var response = await Save(browser, water, ("Amount", "25"), ("Also", $"{power},{gas}"));
        var message = Message(await Page(browser, response.Headers.Location!.ToString()));

        Assert.StartsWith("Saved: 3 lines", message);
        Assert.Contains("Which 3 lines Water Power Gas", message);
    }

    [Fact]
    public async Task Three_parts_of_one_line_saved_at_once_are_counted_and_named()
    {
        var browser = await SignedIn();
        var (car, home, travel) = (Add("Insurance", "car", 20), Add("Insurance", "home", 20), Add("Insurance", "travel", 20));

        var response = await Save(browser, car, ("Amount", "25"), ("Also", $"{home},{travel}"));
        var message = Message(await Page(browser, response.Headers.Location!.ToString()));

        Assert.StartsWith("Saved: Insurance, 3 parts", message);
        Assert.Contains("Which 3 parts car home travel", message);
    }

    [Fact]
    public async Task The_lines_with_a_planned_change_are_listed_when_there_are_three()
    {
        var browser = await SignedIn();
        var (water, power, gas, heat) =
            (Add("Water", null, 20), Add("Power", null, 20), Add("Gas", null, 20), Add("Heat", null, 20));
        foreach (var id in new[] { water, power, gas })
            Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, January.AddMonths(3)), null, User);

        var response = await Save(browser, heat, ("Amount", "25"), ("Also", $"{water},{power},{gas}"));
        var message = Message(await Page(browser, response.Headers.Location!.ToString()));

        Assert.Contains("A planned change takes over on 1 April 2027 for 3 lines", message);
        Assert.Contains("Which 4 lines Water Power Gas Heat", message);
        Assert.Contains("Planned for 3 lines Water Power Gas", message);
    }

    [Fact]
    public async Task An_amount_saved_on_the_page_of_the_line_can_be_undone()
    {
        var browser = await SignedIn();
        var (kim, _) = Insurance();
        var fields = await Fields(browser, kim);
        var response = await TemporaryHost.Submit(browser, $"/budget/regel/{kim}", $"/budget/regel/{kim}",
        [
            .. With(fields, ("Amount", "2064")).Where(field => field.Name is "Amount" or "Every" or "Unit" or "From"),
            ("Seen", $"{Store.Changes().Where(change => change.LineId == kim).Max(change => change.Id)}"),
            ("Group", "People"), ("Name", "Health insurance"), ("Part", "Kim"),
        ]);
        var saved = await Page(browser, response.Headers.Location!.ToString());

        var undone = await Undo(browser, saved);

        Assert.Equal(1986m, Amount(kim));
        Assert.StartsWith("Undone: Health insurance, Kim € 2.064,00 → € 1.986,00 per year",
            Message(await Page(browser, undone.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task A_stop_after_an_undone_amount_shows_the_amount_that_counted()
    {
        var browser = await SignedIn();
        var id = Add("Water", null, 20);
        var saved = await Page(browser,
            (await Save(browser, id, ("Amount", "25"), ("From", "2027-03-01"))).Headers.Location!.ToString());
        await Undo(browser, saved);
        Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, January), null, User);
        Store.StopLine(id, new DateOnly(2027, 6, 1), User);

        var history = Regex.Replace(await Page(browser, $"/budget/geschiedenis?regel={id}"), "</?small[^>]*>", "");

        var stopped = Regex.Match(history, "<details class=\"change\">.*?</details>", RegexOptions.Singleline).Value;
        Assert.Contains("stopped", stopped);
        Assert.Contains("€ 30,00", stopped);
        Assert.DoesNotContain("€ 20,00", stopped);
    }

    [Fact]
    public async Task A_save_and_an_undo_in_a_row_come_back_at_the_chosen_date()
    {
        var browser = await SignedIn();
        var (kim, _) = Insurance();
        const string shown = "/budget?van=joint&datum=2027-06-01";
        var page = await Page(browser, shown);
        var action = Regex.Match(page, $"action=\"([^\"]*#regel-{kim})\"").Groups[1].Value;
        var fields = With(await Fields(browser, kim), ("Amount", "2064"));

        var saved = await TemporaryHost.Submit(browser, shown, action, [.. fields]);
        var location = saved.Headers.Location!.ToString();
        var undone = await Undo(browser, await Page(browser, location));

        Assert.Contains("datum=2027-06-01", action);
        Assert.Contains("&datum=2027-06-01", location);
        Assert.Contains("&datum=2027-06-01", undone.Headers.Location!.ToString());
        Assert.Contains("value=\"2027-06-01\"", await Page(browser, undone.Headers.Location!.ToString()));
        Assert.Equal(1986m, Amount(kim));
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private (long Kim, long Sam) Insurance()
    {
        Store.AddIncome(new Income("Kim", 3000, null), User);
        Store.AddIncome(new Income("Sam", 2000, null), User);
        return (Add("Health insurance", "Kim", 1986, Rhythm.Yearly), Add("Health insurance", "Sam", 1986, Rhythm.Yearly));
    }

    private long Add(string name, string? part, decimal amount, Rhythm? rhythm = null) => Store.AddLine(
        new NewLine(BudgetView.Joint, "People", name, part, LineKind.Bill,
            new AmountVersion(amount, rhythm ?? Rhythm.Monthly, null)),
        User);

    private decimal Amount(long id) => Store.Lines().Single(line => line.Id == id).On(new DateOnly(2027, 2, 1))!.Amount;

    private static string Block(string page, long id, string end = "</form>")
    {
        var start = page.IndexOf($"id=\"regel-{id}\"", StringComparison.Ordinal);
        return Regex.Replace(page[start..page.IndexOf(end, start, StringComparison.Ordinal)], ">\\s+", "> ");
    }

    private static async Task<string> Row(HttpClient browser, long id) => Block(await Page(browser, "/budget"), id);

    private static async Task<List<(string Name, string Value)>> Fields(HttpClient browser, long id) =>
        FieldsOf(await Row(browser, id));

    private static List<(string Name, string Value)> FieldsOf(string row)
    {
        var fields = Regex.Matches(row, "<input[^>]*>")
            .Select(match => match.Value)
            .Where(input => !input.Contains("__Request") && (!input.Contains("checkbox") || input.Contains("checked=")))
            .Select(input => (Attribute(input, "name"), Attribute(input, "value")))
            .ToList();
        fields.AddRange(new[] { "Group", "Unit" }.Select(name => (name, Selected(row, name))));
        return fields;
    }

    private static string Selected(string row, string name) => Regex.Match(
        Regex.Match(row, $"<select name=\"{name}\">.*?</select>", RegexOptions.Singleline).Value,
        "value=\"([^\"]*)\" selected").Groups[1].Value;

    private static string Attribute(string tag, string name) => Regex.Match(tag, $" {name}=\"([^\"]*)\"").Groups[1].Value;

    private static List<(string Name, string Value)> With(
        List<(string Name, string Value)> fields, params (string Name, string Value)[] changed) =>
        [
            .. fields.Where(field => changed.All(other => other.Name != field.Name)),
            .. changed.SelectMany(other => other.Value.Split(',', other.Name == "Also"
                    ? StringSplitOptions.RemoveEmptyEntries
                    : StringSplitOptions.None)
                .Select(value => (other.Name, other.Name == "Also" ? value : other.Value)).Distinct()),
        ];

    private static Task<HttpResponseMessage> Post(HttpClient browser, long id, List<(string Name, string Value)> fields) =>
        TemporaryHost.Submit(browser, "/budget", $"/budget?van=joint#regel-{id}", [.. fields]);

    private static async Task<HttpResponseMessage> Save(
        HttpClient browser, long id, params (string Name, string Value)[] changed) =>
        await Post(browser, id, With(await Fields(browser, id), changed));

    private static Task<HttpResponseMessage> Undo(HttpClient browser, string saved)
    {
        var form = Regex.Match(saved, "<form method=\"post\" action=\"([^\"]*handler=Undo[^\"]*)\">(.*?)</form>",
            RegexOptions.Singleline);
        var fields = Regex.Matches(form.Groups[2].Value, "<input type=\"hidden\" name=\"(change|open)\" value=\"([^\"]*)\">")
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value));
        return TemporaryHost.Submit(browser, "/budget", form.Groups[1].Value, [.. fields]);
    }

    private static string Message(string page)
    {
        var section = Regex.Match(page, "<section class=\"saved[^\"]*\" role=\"status\">(.*?)</section>", RegexOptions.Singleline);
        Assert.True(section.Success, "The page has no message.");
        var text = Regex.Replace(section.Groups[1].Value, "<input[^>]*>|</?(small|s|strong|a|button|form)\\b[^>]*>", "");
        return Regex.Replace(Regex.Replace(text, "<[^>]*(>|$)", " "), "\\s+", " ").Trim();
    }

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _host.Services.GetRequiredService<Users>().Rename(User, "Sam");
        _clock.Fixed = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        return browser;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset? Fixed { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }
}
