using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class UpdatePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Address = "/budget/bijwerken";

    private static readonly DateOnly January = new(2027, 1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Clock _clock = new();
    private readonly TemporaryHost _host = new();

    public UpdatePageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Twelve_of_a_hundred_amounts_are_saved_in_one_transaction_and_Undo_takes_all_twelve_back()
    {
        var browser = await SignedIn();
        var ids = Enumerable.Range(0, 100).Select(index => Add($"Line {index:000}", 10)).ToList();
        var changed = ids.Take(12).ToList();
        var writes = 0;
        Store.Written += () => writes++;

        var saved = await Save(browser, [.. changed.Select(id => ($"a{id}", "11"))]);
        var page = await Follow(browser, saved);

        Assert.Equal(1, writes);
        Assert.All(changed, id => Assert.Equal((2, 11m), (Line(id).Versions.Count, Amount(id))));
        Assert.All(ids.Skip(12), id => Assert.Single(Line(id).Versions));
        Assert.Equal(
            "Saved: 12 amounts from 1 January 2027 Joint: € 1.012,00 per month € 12,00 more See January 2027 Undo",
            Message(page));

        var undone = await Follow(browser, await Undo(browser, page));

        Assert.All(ids, id => Assert.Equal(10m, Amount(id)));
        Assert.StartsWith("Undone: 12 amounts from 1 January 2027 Joint: € 1.000,00 per month € 12,00 less", Message(undone));
    }

    [Fact]
    public async Task Undo_is_refused_when_one_of_the_saved_amounts_changed_after_it()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var power = Add("Power", 30);
        var page = await Follow(browser, await Save(browser, ($"a{water}", "21"), ($"a{power}", "31")));
        Store.ChangeAmount(power, new AmountVersion(40, Rhythm.Monthly, January), null, User);
        var changes = Store.Changes().Count;

        var refused = await Follow(browser, await Undo(browser, page));

        Assert.Contains("Sam changed Power after this save. Nothing is undone.", refused);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal((21m, 40m), (Amount(water), Amount(power)));
    }

    [Fact]
    public async Task More_fields_than_a_form_may_hold_by_default_are_saved_at_once()
    {
        var browser = await SignedIn(Timeout.InfiniteTimeSpan);
        var ids = Enumerable.Range(0, 600).Select(index => Add($"Line {index:000}", 1)).ToList();

        var page = await Follow(browser, await Save(browser, [.. ids.Select(id => ($"a{id}", "2"))]));

        Assert.StartsWith("Saved: 600 amounts from 1 January 2027", Message(page));
        Assert.All(ids, id => Assert.Equal(2m, Amount(id)));
        await Follow(browser, await Undo(browser, page));
        Assert.All(ids, id => Assert.Equal(1m, Amount(id)));
    }

    [Fact]
    public async Task One_wrong_amount_saves_nothing_keeps_everything_and_gives_the_first_wrong_field_the_focus()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var kim = Add("Phone", 25, owner: "Kim");
        var sam = Add("Gym", 30, owner: "Sam");
        var changes = Store.Changes().Count;

        var response = await Save(browser, ($"a{water}", "22"), ($"a{kim}", "abc"), ($"a{sam}", "-1"));
        var page = await Html(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal(("22", "abc", "-1"), (Value(page, water), Value(page, kim), Value(page, sam)));
        Assert.Contains("This is not an amount.", page);
        Assert.Contains("An amount cannot be below zero.", page);
        Assert.Contains("autofocus=\"autofocus\"", Input(page, kim));
        Assert.Single(Regex.Matches(page, "autofocus="));
        Assert.Matches("value=\"Kim\" checked=\"checked\"", page);
        Assert.Contains("<strong data-count>2 amounts cannot be read</strong>", page);
    }

    [Fact]
    public async Task A_line_changed_after_the_page_was_opened_is_named_and_the_rest_stays_typed()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var power = Add("Power", 30);
        var fields = await Fields(browser);
        Store.ChangeAmount(power, new AmountVersion(35, Rhythm.Monthly, January), null, User);
        var changes = Store.Changes().Count;

        var page = await Html(await Post(browser, "?handler=Save",
            With(fields, ($"a{water}", "22"), ($"a{power}", "33"))));

        Assert.Contains("Sam changed Power while you were busy. Nothing is saved.", page);
        Assert.Contains("You entered “33”.", page);
        Assert.Equal(("22", "35,00"), (Value(page, water), Value(page, power)));
        Assert.Equal(changes, Store.Changes().Count);

        await Post(browser, "?handler=Save", Parse(page));

        Assert.Equal((22m, 35m), (Amount(water), Amount(power)));
    }

    [Fact]
    public async Task A_date_on_which_a_typed_line_is_different_saves_nothing_until_it_is_seen()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        Store.ChangeAmount(water, new AmountVersion(300, Rhythm.Yearly, January.AddMonths(3)), null, User);
        var changes = Store.Changes().Count;

        var page = await Html(await Save(browser, ($"a{water}", "25"), ("From", "2027-05-01")));

        Assert.Contains("On 1 May 2027 this is € 300,00 per year, not € 20,00 per month. Check what you typed.", page);
        Assert.Equal("25", Value(page, water));
        Assert.Contains("per year", page);
        Assert.Equal(changes, Store.Changes().Count);

        var saved = await Follow(browser, await Post(browser, "?handler=Save", Parse(page)));

        Assert.StartsWith("Saved: 1 amount from 1 May 2027", Message(saved));
        Assert.Equal(25m, Line(water).On(January.AddMonths(4))!.Amount);
    }

    [Fact]
    public async Task The_same_number_with_another_rhythm_on_the_date_is_not_dropped()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        Store.ChangeAmount(water, new AmountVersion(300, Rhythm.Yearly, January.AddMonths(3)), null, User);
        var changes = Store.Changes().Count;

        var page = await Html(await Save(browser, ($"a{water}", "300"), ("From", "2027-05-01")));

        Assert.Contains("On 1 May 2027 this is € 300,00 per year, not € 20,00 per month. Check what you typed.", page);
        Assert.Equal("300", Value(page, water));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task A_typed_line_that_does_not_count_on_the_date_is_named_and_stays_on_the_page()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        Store.StopLine(water, January.AddMonths(2), User);
        var changes = Store.Changes().Count;

        var page = await Html(await Save(browser, ($"a{water}", "25"), ("From", "2027-05-01")));

        Assert.Contains("Water does not count on 1 May 2027.", page);
        Assert.Equal("25", Value(page, water));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task A_wrong_date_saves_nothing_and_keeps_what_was_typed()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var changes = Store.Changes().Count;

        var page = await Html(await Save(browser, ($"a{water}", "25"), ("From", "")));

        Assert.Contains("Enter a valid date.", page);
        Assert.Equal("25", Value(page, water));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task Check_shows_the_count_and_the_total_and_saves_nothing()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var tax = Add("Tax", 120, Rhythm.Yearly);
        var changes = Store.Changes().Count;

        var page = await Html(await Post(browser, "", With(await Fields(browser), ($"a{water}", "22"), ($"a{tax}", "132"))));

        Assert.Contains("<strong data-count>2 amounts changed</strong>", page);
        Assert.Equal("€ 33,00 per month, € 3,00 more", Totals(page)["joint"]);
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task Saving_without_a_change_says_so()
    {
        var browser = await SignedIn();
        Add("Water", 20);
        var changes = Store.Changes().Count;

        var page = await Follow(browser, await Save(browser));

        Assert.Equal("Saved. Nothing changed.", Message(page));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task The_message_names_the_other_budget_and_a_planned_change()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var phone = Add("Phone", 25, owner: "Kim");
        Store.ChangeAmount(water, new AmountVersion(30, Rhythm.Monthly, January.AddMonths(3)), null, User);

        var page = await Follow(browser, await Save(browser, ($"a{water}", "22"), ($"a{phone}", "26")));

        Assert.Contains("A planned change takes over on 1 April 2027 for Water.", Message(page));
        Assert.Contains("Per month Change Kim € 26,00 € 1,00 more", Message(page));
    }

    [Fact]
    public async Task A_planned_change_of_more_lines_is_counted_and_the_lines_are_listed()
    {
        var browser = await SignedIn();
        var (water, power) = (Add("Water", 20), Add("Power", 40));
        foreach (var id in new[] { water, power })
            Store.ChangeAmount(id, new AmountVersion(50, Rhythm.Monthly, January.AddMonths(3)), null, User);

        var page = await Follow(browser, await Save(browser, ($"a{water}", "22"), ($"a{power}", "44")));

        Assert.Contains("A planned change takes over on 1 April 2027 for 2 lines.", Message(page));
        Assert.Contains("Which 2 lines Water Power", Message(page));
    }

    [Fact]
    public async Task The_message_names_only_the_amount_that_can_be_read_in_two_ways()
    {
        var browser = await SignedIn();
        var rent = Add("Rent", 1000);
        var water = Add("Water", 20);

        var page = await Follow(browser, await Save(browser, ($"a{rent}", "1.100"), ($"a{water}", "22")));

        var message = Message(page);
        Assert.Contains("You typed 1.100 for Rent: saved as € 1.100,00.", message);
        Assert.Single(Regex.Matches(message, "You typed"));
    }

    [Fact]
    public async Task Two_amounts_that_can_be_read_in_two_ways_are_each_in_a_row()
    {
        var browser = await SignedIn();
        var rent = Add("Rent", 1000);
        var food = Add("Food", 500);

        var page = await Follow(browser, await Save(browser, ($"a{rent}", "1.100"), ($"a{food}", "1.234")));

        var message = Message(page);
        Assert.Contains("Check 2 amounts that you typed Typed Saved as", message);
        Assert.Contains("Rent 1.100 € 1.100,00", message);
        Assert.Contains("Food 1.234 € 1.234,00", message);
    }

    [Fact]
    public async Task After_Undo_the_budget_of_the_open_tab_stays_the_main_one()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var phone = Add("Phone", 25, owner: "Kim");
        var saved = await Follow(browser,
            await Save(browser, ($"a{water}", "22"), ($"a{phone}", "26"), ("Tab", "Kim")));

        var undone = await Follow(browser, await Undo(browser, saved));

        Assert.Equal(
            "Undone: 2 amounts from 1 January 2027 Per month Change Joint € 20,00 € 2,00 less " +
            "Kim: € 25,00 per month € 1,00 less See January 2027 Undo",
            Message(undone));
    }

    [Fact]
    public async Task The_page_has_every_amount_in_order_with_its_rhythm_and_the_budget_page_leads_to_it()
    {
        var browser = await SignedIn();
        var food = Add("Food", 585);
        var taxes = Add("Taxes", 436.20m, Rhythm.Yearly);
        var water = Add("Water", 63.60m, Rhythm.EveryMonths(3));
        var dog = Add("Dog food", 52, Rhythm.EveryWeeks(4));

        var budget = await Page(browser, "/budget");
        var page = await Page(browser, Address);

        Assert.Contains("href=\"/budget/bijwerken?van=joint\">Update all amounts</a>", budget);
        Assert.Contains("name=\"From\" value=\"2027-01-01\"", page);
        Assert.DoesNotContain("tabindex", page);
        Assert.Equal([food, taxes, water, dog], Regex.Matches(page, "name=\"a(\\d+)\"").Select(match => long.Parse(match.Groups[1].Value)));
        var how = Regex.Matches(page, "<span class=\"how\">([^<]*)").Select(match => match.Groups[1].Value.Trim());
        Assert.Equal(["per month", "per year", "every 3 months", "every 4 weeks"], how);
        var css = await browser.GetStringAsync("/app.css");
        Assert.Contains(".update .leaf .how { display: block;", css);
    }

    [Fact]
    public async Task The_total_of_the_script_is_the_total_of_the_server_and_of_the_budget_after_saving()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Kim", 3000, null), User);
        var rent = Add("Rent", 1012.35m);
        var tax = Add("Tax", 436.20m, Rhythm.Yearly);
        var water = Add("Water", 63.61m, Rhythm.EveryMonths(3));
        var dog = Add("Dog food", 52.03m, Rhythm.EveryWeeks(4));
        var odd = Add("Odd", 100, Rhythm.EveryMonths(7));
        var refund = Add("Refund", 1200, Rhythm.Yearly, kind: LineKind.Refund);
        var phone = Add("Phone", 25, owner: "Kim");
        (string Name, string Value)[] typed =
        [
            ($"a{rent}", "1.100,10"), ($"a{tax}", "455,05"), ($"a{water}", "70.02"), ($"a{dog}", "53,99"),
            ($"a{odd}", "101,01"), ($"a{refund}", "€ 1.000"), ($"a{phone}", "27,50"),
        ];
        var page = await Page(browser, Address);

        var script = Script(page, [.. typed.Select(field => new Step(field.Name, field.Value))])[^2];
        var server = await Html(await Post(browser, "", With(Parse(page), typed)));
        await Save(browser, typed);

        Assert.Equal("7 amounts changed", script.Count);
        Assert.Equal(Totals(server), script.Totals);
        foreach (var (owner, total) in script.Totals)
        {
            var saved = BudgetView.Of(Store.Lines(), Store.Incomes(), owner, January).All.Total.PerMonth;
            Assert.StartsWith($"{Dutch.Euro(saved)} per month", total);
        }
    }

    [Fact]
    public async Task The_script_warns_about_changes_marks_wrong_amounts_and_offers_the_same_for_the_other()
    {
        var browser = await SignedIn();
        var kim = Add("Health insurance", 1986, Rhythm.Yearly, part: "Kim");
        var sam = Add("Health insurance", 1986, Rhythm.Yearly, part: "Sam");
        Store.AddIncome(new Income("Kim", 3000, null), User);
        Store.AddIncome(new Income("Sam", 2000, null), User);
        var page = await Page(browser, Address);

        var states = Script(page, new Step($"a{kim}", "2.064,00"), new Step($"a{sam}", "", Press: true));
        var wrong = Script(page, new Step($"a{kim}", "12,345,6"))[1];

        Assert.Contains("Same for Sam</button>", page);
        Assert.Equal(("Nothing changed yet", false), (states[0].Count, states[0].Warns));
        Assert.Equal([$"a{sam}"], states[1].Same);
        Assert.True(states[1].Warns);
        Assert.Equal("2 amounts changed", states[2].Count);
        Assert.Equal("€ 344,00 per month, € 13,00 more", states[2].Totals["joint"]);
        Assert.Empty(states[2].Same);
        Assert.False(states[^1].Warns);
        Assert.Equal("1 amount cannot be read", wrong.Count);
    }

    [Fact]
    public async Task The_script_keeps_a_rejected_amount_marked_until_it_is_edited()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var power = Add("Power", 30);
        Store.StopLine(water, January.AddMonths(2), User);
        var page = await Html(await Save(browser, ($"a{water}", "25"), ($"a{power}", "31"), ("From", "2027-05-01")));

        var states = Script(page, new Step($"a{power}", "32"), new Step($"a{water}", "26"));

        Assert.Equal([$"a{water}"], states[0].Invalid);
        Assert.Equal([$"a{water}"], states[1].Invalid);
        Assert.Empty(states[2].Invalid);
    }

    [Fact]
    public async Task The_script_shows_Check_in_place_of_the_total_while_the_date_is_different()
    {
        var browser = await SignedIn();
        var water = Add("Water", 20);
        var page = await Page(browser, Address);

        var states = Script(page, new Step($"a{water}", "22"), new Step("From", "2027-05-01"),
            new Step("From", "2027-01-01"));

        Assert.Equal(("€ 22,00 per month, € 2,00 more", false), (states[1].Totals["joint"], states[1].Check));
        Assert.Equal(("Check shows the total from this date", true), (states[2].Totals["joint"], states[2].Check));
        Assert.Equal(("€ 22,00 per month, € 2,00 more", false), (states[3].Totals["joint"], states[3].Check));
    }

    [Fact]
    public async Task Enter_goes_to_the_next_amount_in_view_and_does_not_send_the_form()
    {
        var browser = await SignedIn();
        var water = Add("Water", 30);
        var gas = Add("Gas", 25);
        var phone = Add("Phone", 22);
        var power = Add("Power", 20);
        var page = await Page(browser, Address);

        var state = Script(page, [gas], [phone], new Step($"a{water}", "", Enter: true))[1];

        Assert.True(state.Prevented);
        Assert.Equal($"a{power}", state.Focused);
    }

    [Fact]
    public async Task A_full_reserve_counts_as_on_the_budget_page_and_a_changed_reserve_asks_to_check()
    {
        var browser = await SignedIn();
        var rent = Add("Rent", 900);
        var pests = Add("Pest control", 200, Rhythm.Yearly, kind: LineKind.Reserve);
        _host.Services.GetRequiredService<BalanceStore>().Save(new PotSettings(250,
            new Dictionary<long, ReserveStart> { [pests] = new(new DateOnly(2026, 11, 15), 200) },
            new Dictionary<long, int?>()), _host.Services.GetRequiredService<BalanceStore>().Revision);
        var page = await Page(browser, Address);

        var states = Script(page, new Step($"a{rent}", "910"), new Step($"a{pests}", "400"));
        var check = await Html(await Post(browser, "", With(Parse(page), ($"a{rent}", "910"), ($"a{pests}", "400"))));
        var checkedState = Script(check)[0];
        var saved = await Follow(browser, await Save(browser, ($"a{rent}", "910"), ($"a{pests}", "400")));
        var budget = await Page(browser, "/budget?datum=2027-01-01");

        Assert.Contains("per year · stop saving · full, does not count", page);
        Assert.Equal("€ 900,00 per month", states[0].Totals[BudgetView.Joint]);
        Assert.Equal("€ 910,00 per month, € 10,00 more", states[1].Totals[BudgetView.Joint]);
        Assert.False(states[1].Check);
        Assert.Equal("Check shows the total with this reserve", states[2].Totals[BudgetView.Joint]);
        Assert.True(states[2].Check);
        Assert.Equal("€ 943,33 per month, € 43,33 more", checkedState.Totals[BudgetView.Joint]);
        Assert.Equal(Totals(check)[BudgetView.Joint], checkedState.Totals[BudgetView.Joint]);
        Assert.Contains("€ 943,33 per month", Message(saved));
        Assert.Contains("€ 943<small>,33</small>", budget);
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(string name, decimal amount, Rhythm? rhythm = null, string owner = BudgetView.Joint,
        string? part = null, LineKind kind = LineKind.Bill) => Store.AddLine(
        new NewLine(owner, "Home", name, part, kind, new AmountVersion(amount, rhythm ?? Rhythm.Monthly, null)), User);

    private BudgetLine Line(long id) => Store.Lines().Single(line => line.Id == id);

    private decimal Amount(long id) => Line(id).On(new DateOnly(2027, 2, 1))!.Amount;

    private static string Input(string page, long id) => Regex.Match(page, $"<input[^>]*name=\"a{id}\"[^>]*>").Value;

    private static string Value(string page, long id) => Attribute(Input(page, id), "value");

    private static string Attribute(string tag, string name) => Regex.Match(tag, $" {name}=\"([^\"]*)\"").Groups[1].Value;

    private static List<(string Name, string Value)> Parse(string page)
    {
        var form = Regex.Match(page, "<form id=\"update\".*?</form>", RegexOptions.Singleline).Value;
        return Regex.Matches(form, "<input[^>]*>")
            .Select(match => match.Value)
            .Where(input => !input.Contains("__Request") && (!input.Contains("radio") || input.Contains("checked=")))
            .Select(input => (Attribute(input, "name"), Attribute(input, "value")))
            .ToList();
    }

    private static async Task<List<(string Name, string Value)>> Fields(HttpClient browser) =>
        Parse(await Page(browser, Address));

    private static List<(string Name, string Value)> With(
        List<(string Name, string Value)> fields, params (string Name, string Value)[] changed) =>
        [.. fields.Where(field => changed.All(other => other.Name != field.Name)), .. changed];

    private static Task<HttpResponseMessage> Post(HttpClient browser, string handler, List<(string Name, string Value)> fields) =>
        TemporaryHost.Submit(browser, Address, Address + handler, [.. fields]);

    private static async Task<HttpResponseMessage> Save(HttpClient browser, params (string Name, string Value)[] changed) =>
        await Post(browser, "?handler=Save", With(await Fields(browser), changed));

    private static Task<HttpResponseMessage> Undo(HttpClient browser, string saved)
    {
        var form = Regex.Match(saved, "<form method=\"post\" action=\"([^\"]*handler=Undo[^\"]*)\">(.*?)</form>",
            RegexOptions.Singleline);
        var fields = Regex.Matches(form.Groups[2].Value, "<input type=\"hidden\" name=\"(change)\" value=\"([^\"]*)\">")
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value));
        return TemporaryHost.Submit(browser, "/budget", form.Groups[1].Value, [.. fields]);
    }

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Page(browser, response.Headers.Location!.ToString());
    }

    private static string Message(string page)
    {
        var section = Regex.Match(page, "<section class=\"saved[^\"]*\" role=\"status\">(.*?)</section>", RegexOptions.Singleline);
        Assert.True(section.Success, "The page has no message.");
        var text = Regex.Replace(section.Groups[1].Value, "<input[^>]*>|</?(small|s|strong|a|button|form)\\b[^>]*>", "");
        return Regex.Replace(Regex.Replace(text, "<[^>]*(>|$)", " "), "\\s+", " ").Trim();
    }

    private static Dictionary<string, string> Totals(string page) =>
        Regex.Matches(page, "data-budget=\"([^\"]*)\"[^>]*>[^<]*<span data-total>([^<]*)<")
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);

    private static List<State> Script(string page, params Step[] steps) => Script(page, [], [], steps);

    private static List<State> Script(string page, long[] outOfView, long[] inClosedGroup, params Step[] steps)
    {
        var fields = Regex.Matches(page, "<input[^>]*data-old=[^>]*>").Select(match => match.Value).Select(input => new
        {
            Name = Attribute(input, "name"), Value = Attribute(input, "value"), Old = Attribute(input, "data-old"),
            Times = Attribute(input, "data-times"), Over = Attribute(input, "data-over"),
            Owner = Attribute(input, "data-owner"), Twin = Attribute(input, "data-twin"),
            Invalid = Attribute(input, "aria-invalid"), Reserve = Attribute(input, "data-reserve"),
            Hidden = outOfView.Any(id => Attribute(input, "name") == $"a{id}"),
            Collapsed = inClosedGroup.Any(id => Attribute(input, "name") == $"a{id}"),
        });
        var sent = new
        {
            Fields = fields, Steps = steps,
            Budgets = Totals(page).Keys.Select(owner =>
            {
                var tag = Regex.Match(page, $"<span [^>]*data-budget=\"{Regex.Escape(owner)}\"[^>]*>").Value;
                return new
                {
                    Owner = owner, ReserveBefore = Attribute(tag, "data-reserve-before"),
                    ReserveAfter = Attribute(tag, "data-reserve-after"),
                };
            }),
            Tab = BudgetView.Joint,
            Date = "2027-01-01", Shown = "2027-01-01",
        };
        var start = new ProcessStartInfo("node")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "update-page.js"), Path.Combine(AppContext.BaseDirectory, "edit.js") },
        };
        using var node = Process.Start(start)!;
        node.StandardInput.Write(JsonSerializer.Serialize(sent, Json));
        node.StandardInput.Close();
        var error = node.StandardError.ReadToEndAsync();
        var output = node.StandardOutput.ReadToEnd();
        node.WaitForExit();
        Assert.True(node.ExitCode == 0, error.Result);
        return JsonSerializer.Deserialize<List<State>>(output, Json)!;
    }

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn(TimeSpan? timeout = null)
    {
        var browser = _host.CreateBrowser(timeout);
        await _host.SignIn(browser, Listed);
        _host.Services.GetRequiredService<Users>().Rename(User, "Sam");
        _clock.Fixed = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        return browser;
    }

    private sealed record Step(string Name, string Value, bool Press = false, bool Enter = false);

    private sealed record State(string Count, Dictionary<string, string> Totals, bool Check, string[] Same, string[] Changed, string[] Invalid,
        string? Focused, bool Prevented, bool Warns);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset? Fixed { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }
}
