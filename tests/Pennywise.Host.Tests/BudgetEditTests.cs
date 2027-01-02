using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BudgetEditTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public BudgetEditTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task A_new_line_form_starts_on_the_first_day_of_the_next_month()
    {
        var browser = await SignedIn();

        var page = await Page(browser, "/budget/regel");

        var next = BudgetForms.Input(BudgetForms.FirstOfNextMonth(TimeProvider.System));
        Assert.Contains($"name=\"From\" value=\"{next}\"", page);
        Assert.Contains("Add a line", page);
        Assert.DoesNotContain("Stop the line", page);
    }

    [Fact]
    public async Task The_income_page_has_one_row_for_each_person_with_the_amount_on_the_first_of_the_next_month()
    {
        var browser = await SignedIn();
        var next = BudgetForms.FirstOfNextMonth(TimeProvider.System);
        Store.AddIncome(new Income("Kim", 2000, null), User);
        Store.AddIncome(new Income("Kim", 2500, next.AddDays(-1)), User);
        Store.AddIncome(new Income("Kim", 3000, next.AddDays(1)), User);
        Store.AddIncome(new Income("Robin", 1000, null), User);

        var page = await Page(browser, "/budget/inkomen");

        Assert.Contains($"<h2>Income per month on {Dutch.Date(next)}</h2>", page);
        var rows = Regex.Matches(page, "<div class=\"fr\"><span class=\"nm\"><bdi>([^<]*)</bdi></span><span class=\"f\"><span class=\"n\">([^\n]*)</span></span></div>")
            .Select(row => (row.Groups[1].Value, Regex.Replace(row.Groups[2].Value, "<[^>]*>", "")));
        Assert.Equal([("Kim", "€ 2.500,00"), ("Robin", "€ 1.000,00")], rows);
    }

    [Fact]
    public async Task A_new_line_is_saved_and_the_message_shows_the_new_total()
    {
        var browser = await SignedIn();

        var page = await Saved(browser, "/budget/regel", Fields(0, "1.234", "2027-03-01", note: "Nieuw contract"));

        var line = Assert.Single(Store.Lines());
        Assert.Equal(1234m, line.On(new DateOnly(2027, 3, 1))!.Amount);
        Assert.Null(line.On(new DateOnly(2027, 2, 28)));
        Assert.Equal(
            "Added: Water € 1.234,00 per month From 1 March 2027, until you stop it You typed 1.234. I meant € 1,23 " +
            "Joint: € 1.234,00 per month € 1.234,00 more See March 2027", Message(page));
        Assert.Contains("Line added: € 1.234,00 per month, from 1 March 2027. Note: Nieuw contract", page);
    }

    [Fact]
    public async Task A_new_amount_from_March_leaves_February_and_is_in_the_history_with_name_date_and_note()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "35,50", "2027-03-01", note: "Hoger tarief"));

        var line = Assert.Single(Store.Lines());
        Assert.Equal(20m, line.On(new DateOnly(2027, 2, 28))!.Amount);
        Assert.Equal(35.5m, line.On(new DateOnly(2027, 3, 1))!.Amount);
        var today = Dutch.Date(BudgetForms.Today(TimeProvider.System));
        Assert.Contains(
            $"{today}, Sam: Amount: € 20,00 per month → € 35,50 per month, from 1 March 2027. Note: Hoger tarief", page);
        Assert.Equal(
            "Saved: Water € 20,00 → € 35,50 per month From 1 March 2027 Joint: € 35,50 per month € 15,50 more See March 2027 Undo",
            Message(page));
    }

    [Fact]
    public async Task A_change_before_a_later_amount_shows_the_last_day()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.ChangeAmount(id, new AmountVersion(50, Rhythm.Monthly, new DateOnly(2027, 7, 1)), null, User);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "10", "2027-03-01"));

        Assert.Equal(
            "Saved: Water € 20,00 → € 10,00 per month From 1 March 2027 until 30 June 2027 " +
            "Joint: € 10,00 per month € 10,00 less See March 2027 Undo", Message(page));
    }

    [Theory]
    [InlineData("abc", "This is not an amount.")]
    [InlineData("-5", "An amount cannot be below zero.")]
    [InlineData("", "Enter an amount.")]
    [InlineData("12,345", "This is not an amount.")]
    public async Task A_wrong_amount_changes_nothing_and_keeps_what_was_typed(string amount, string message)
    {
        var browser = await SignedIn();
        var id = Add(20);
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), amount, "2027-03-01", name: "Drinkwater"));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"<p class=\"error\">{message}", page);
        Assert.Contains($"name=\"Amount\" value=\"{amount}\" aria-invalid=\"true\"", page);
        Assert.Contains("name=\"Name\" value=\"Drinkwater\"", page);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal("Water", Assert.Single(Store.Lines()).Name);
    }

    [Theory]
    [InlineData("Every", "0", "Enter a whole number from 1 to 600.")]
    [InlineData("From", "1-3-2027", "Enter a valid date.")]
    [InlineData("Group", " ", "Enter a group.")]
    [InlineData("Name", "", "Enter a name.")]
    public async Task A_wrong_field_shows_a_message_and_saves_nothing(string field, string value, string message)
    {
        var browser = await SignedIn();
        var fields = Fields(0, "10", "2027-03-01").Where(pair => pair.Name != field).Append((field, value)).ToArray();

        var response = await Post(browser, "/budget/regel", fields);

        Assert.Contains(message, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Empty(Store.Lines());
    }

    [Fact]
    public async Task A_line_changed_by_somebody_else_shows_the_new_value_and_asks_again()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var seen = Seen(id);
        Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, new DateOnly(2000, 1, 1)), null, User);

        var response = await Post(browser, $"/budget/regel/{id}", Fields(seen, "40", "2027-03-01"));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains("Sam changed this line while you were busy. Nothing is saved.", page);
        Assert.Contains("name=\"Amount\" value=\"30,00\"", page);
        Assert.Contains("You entered this amount: “40”.", page);
        Assert.Contains($"name=\"Seen\" value=\"{Seen(id)}\"", page);
        Assert.Equal(30m, Assert.Single(Store.Lines()).On(new DateOnly(2027, 3, 1))!.Amount);
    }

    [Fact]
    public async Task A_new_name_alone_adds_no_amount()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "20,00", "2027-03-01", name: "Drinkwater"));

        Assert.Equal("Saved: Water is now called Drinkwater", Message(page));
        Assert.Single(Assert.Single(Store.Lines()).Versions);
    }

    [Fact]
    public async Task A_rename_is_in_the_history_with_name_date_and_note()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}",
            Fields(Seen(id), "20,00", "2027-03-01", name: "Drinkwater", note: "Andere leverancier"));

        var today = Dutch.Date(BudgetForms.Today(TimeProvider.System));
        Assert.Contains($"{today}, Sam: Name: Wonen / Water → Wonen / Drinkwater. Note: Andere leverancier", page);
        Assert.Equal([ChangeKind.LineAdded, ChangeKind.LineRenamed], Store.Changes().Select(change => change.Kind));
    }

    [Fact]
    public async Task A_new_name_and_amount_in_one_save_both_have_name_date_and_note_in_the_history()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}",
            Fields(Seen(id), "25", "2027-03-01", name: "Drinkwater", note: "Andere leverancier"));

        var today = Dutch.Date(BudgetForms.Today(TimeProvider.System));
        Assert.Contains($"{today}, Sam: Name: Wonen / Water → Wonen / Drinkwater. Note: Andere leverancier", page);
        Assert.Contains(
            $"{today}, Sam: Amount: € 20,00 per month → € 25,00 per month, from 1 March 2027. Note: Andere leverancier", page);
        Assert.Equal(
            "Saved: Drinkwater € 20,00 → € 25,00 per month From 1 March 2027 Joint: € 25,00 per month € 5,00 more See March 2027 Undo",
            Message(page));
    }

    [Theory]
    [InlineData("Group", 100)]
    [InlineData("Name", 100)]
    [InlineData("Part", 100)]
    [InlineData("Note", 500)]
    public async Task A_text_that_is_too_long_on_the_line_form_saves_nothing(string field, int most)
    {
        var browser = await SignedIn();

        var response = await Post(browser, "/budget/regel",
            With(Fields(0, "10", "2027-03-01"), (field, new string('a', most + 1))));

        Assert.Contains($"<p class=\"error\">Use at most {most} characters.", await Html(response));
        Assert.Empty(Store.Changes());
    }

    [Fact]
    public async Task An_owner_that_is_too_long_on_the_correct_form_saves_nothing()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var response = await Post(browser, $"/budget/regel/{id}?handler=Correct",
            Correction(Seen(id), "Bill", "joint", newOwner: new string('a', 101)));

        Assert.Contains("<p class=\"error\">Use at most 100 characters.", await Html(response));
        Assert.Single(Store.Changes());
    }

    [Fact]
    public async Task A_note_that_is_too_long_on_the_stop_form_stops_nothing()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var response = await Post(browser, $"/budget/regel/{id}?handler=Stop", ("Seen", $"{Seen(id)}"),
            ("StopFrom", "2027-03-01"), ("StopNote", new string('a', 501)));

        Assert.Contains("<p class=\"error\">Use at most 500 characters.", await Html(response));
        Assert.Null(Assert.Single(Store.Lines()).StoppedFrom);
        Assert.Single(Store.Changes());
    }

    [Theory]
    [InlineData("NewOwner", 100)]
    [InlineData("Note", 500)]
    public async Task A_text_that_is_too_long_on_the_income_form_saves_nothing(string field, int most)
    {
        var browser = await SignedIn();

        var response = await Post(browser, "/budget/inkomen", With(
            [("Seen", "0"), ("NewOwner", "Robin"), ("Amount", "100"), ("From", "2027-03-01"), ("Note", "")],
            (field, new string('a', most + 1))));

        Assert.Contains($"<p class=\"error\">Use at most {most} characters.", await Html(response));
        Assert.Empty(Store.Incomes());
    }

    [Fact]
    public async Task A_form_without_a_change_says_that_nothing_is_saved()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), "20", "2027-03-01"));

        Assert.Equal("Saved. Nothing changed.", Message(await Html(response)));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task Stopping_keeps_the_line_before_the_date_and_shows_the_difference()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Stop",
            ("Seen", $"{Seen(id)}"), ("StopFrom", "2027-03-01"), ("StopNote", "Opgezegd"));

        var line = Assert.Single(Store.Lines());
        Assert.NotNull(line.On(new DateOnly(2027, 2, 28)));
        Assert.Null(line.On(new DateOnly(2027, 3, 1)));
        Assert.Equal(
            "Stopped: Water € 20,00 per month Last month: February 2027 Joint: € 0,00 per month € 20,00 less See March 2027",
            Message(page));
        Assert.Contains("Stops from 1 March 2027. Note: Opgezegd", page);
    }

    [Fact]
    public async Task A_stop_that_is_taken_back_counts_again_and_undo_stops_on_the_same_date()
    {
        var browser = await SignedIn();
        var today = BudgetForms.Today(TimeProvider.System);
        var stop = new DateOnly(today.Year, 1, 1);
        var id = Add(20);
        Store.StopLine(id, stop, User);
        Assert.Contains("Keep this line after all", await Page(browser, $"/budget/regel/{id}"));

        var page = await Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Keep", ("Seen", $"{Seen(id)}"));

        var line = Assert.Single(Store.Lines());
        Assert.NotNull(line.On(today));
        Assert.NotNull(line.On(today.AddYears(1)));
        Assert.Equal(
            "Kept: Water € 20,00 per month No stop date any more Joint: € 20,00 per month € 20,00 more " +
            $"See {Dutch.MonthYear(today)} Undo", Message(page));
        Assert.Contains($"Stops from {Dutch.Date(stop)}", page);
        Assert.Contains($"Stop from {Dutch.Date(stop)} taken back", page);
        Assert.DoesNotContain("Keep this line after all", page);
        Assert.Contains("The amount of this line has not changed.",
            await Page(browser, $"/budget/geschiedenis?regel={id}"));

        var kept = $"{Seen(id)}";
        var undone = await Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=StopAgain", ("change", kept));

        Assert.Equal(stop, Assert.Single(Store.Lines()).StoppedFrom);
        Assert.StartsWith("Undone: Water € 20,00 per month Last month: December", Message(undone));

        var again = await Post(browser, $"/budget/regel/{id}?handler=StopAgain", ("change", kept));

        Assert.Contains("changed this line after this save. Nothing is undone.", await Html(again));
        Assert.Equal(4, Store.Changes().Count);
    }

    [Fact]
    public async Task A_stop_is_not_taken_back_when_another_line_took_its_place()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);
        var other = Add(30, new DateOnly(2027, 3, 1));
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}?handler=Keep", ("Seen", $"{Seen(id)}"));

        var page = await Html(response);
        Assert.Contains("<p>Water in the group Wonen (Joint) has taken the place of this line.</p>", page);
        Assert.Contains("<p>This line stays stopped. Nothing is saved.</p>", page);
        Assert.Contains($"href=\"/budget/regel/{other}\"", page);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal(new DateOnly(2027, 3, 1), Store.Lines().Single(line => line.Id == id).StoppedFrom);
    }

    [Fact]
    public async Task A_new_amount_for_a_line_that_stops_shows_the_last_day()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 7, 1), User);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "25", "2027-03-01"));

        Assert.Contains("From 1 March 2027 until 30 June 2027", Message(page));
    }

    [Fact]
    public async Task A_new_amount_after_the_stop_date_is_refused_at_the_date()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), "25", "2027-04-01"));

        Assert.Contains("A new amount must start earlier.",
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Single(Assert.Single(Store.Lines()).Versions);
    }

    [Theory]
    [InlineData("/budget/regel")]
    [InlineData("/budget/inkomen")]
    public async Task A_form_without_the_antiforgery_token_is_refused(string path)
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(path, new FormUrlEncodedContent(
            Fields(0, "10", "2027-03-01").ToDictionary(pair => pair.Name, pair => pair.Value)));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = await browser.GetStringAsync(response.Headers.Location);
        Assert.Contains("The page had expired, so nothing is saved.", WebUtility.HtmlDecode(page));
        Assert.Empty(Store.Changes());
    }

    [Fact]
    public async Task A_line_that_does_not_exist_says_so()
    {
        var browser = await SignedIn();

        var response = await browser.GetAsync("/budget/regel/99");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("This budget line does not exist.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_income_is_saved_from_a_date_with_the_difference_and_the_note()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);
        Store.AddIncome(new Income("Kim", 2000, null), User);

        var page = await Saved(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "3.250,00"), ("From", "2027-03-01"), ("Note", "Loonsverhoging"));

        Assert.Equal(
            "Saved: Income of Robin € 3.000,00 → € 3.250,00 per month From 1 March 2027 " +
            "Total income: € 5.250,00 per month € 250,00 more See March 2027", Message(page));
        Assert.Contains("from 1 March 2027. Note: Loonsverhoging", page);
    }

    [Fact]
    public async Task An_income_before_a_later_one_shows_the_last_day()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3100, new DateOnly(2027, 7, 1)), User);
        Store.AddIncome(new Income("Robin", 3200, new DateOnly(2027, 7, 1)), User);

        var page = await Saved(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "3000"), ("From", "2027-03-01"));

        Assert.Contains("From 1 March 2027 until 30 June 2027", Message(page));
    }

    [Fact]
    public async Task A_wrong_or_stale_income_saves_nothing()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);

        var wrong = await Post(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "abc"), ("From", "2027-03-01"));
        var stale = await Post(browser, "/budget/inkomen", ("Seen", "0"), ("Owner", "Robin"),
            ("Amount", "10"), ("From", "2027-03-01"));

        var wrongPage = WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync());
        Assert.Contains("This is not an amount.", wrongPage);
        Assert.Contains("name=\"Amount\" value=\"abc\"", wrongPage);
        var stalePage = WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync());
        Assert.Contains("Sam changed an income while you were busy.", stalePage);
        Assert.Contains("€ 3.000,00 per month", stalePage);
        Assert.Single(Store.Incomes());
    }

    [Theory]
    [InlineData("2", "years", 24, 0, "2", "years", "every 24 months")]
    [InlineData("50", "years", 600, 0, "50", "years", "every 600 months")]
    [InlineData("24", "months", 24, 0, "2", "years", "every 24 months")]
    [InlineData("4", "weeks", 0, 4, "4", "weeks", "every 4 weeks")]
    [InlineData("600", "weeks", 0, 600, "600", "weeks", "every 600 weeks")]
    public async Task A_rhythm_in_years_or_weeks_is_saved_and_shown_again(
        string every, string unit, int months, int weeks, string shownEvery, string shownUnit, string read)
    {
        var browser = await SignedIn();

        var page = await Saved(browser, "/budget/regel", With(Fields(0, "10", "2027-03-01"), ("Every", every), ("Unit", unit)));

        var line = Assert.Single(Store.Lines());
        var rhythm = Assert.Single(line.Versions).Rhythm;
        Assert.Equal((months, weeks), (rhythm.Months, rhythm.Weeks));
        Assert.Contains($"€ 10,00 {read} From 1 March 2027", Message(page));
        Assert.Contains($"name=\"Every\" value=\"{shownEvery}\"", page);
        Assert.Contains($"<option value=\"{shownUnit}\" selected=\"selected\">", page);
    }

    [Theory]
    [InlineData("51", "years", "Enter a whole number from 1 to 50.")]
    [InlineData("601", "weeks", "Enter a whole number from 1 to 600.")]
    [InlineData("1", "days", "Choose months, weeks or years.")]
    public async Task A_rhythm_out_of_range_saves_nothing(string every, string unit, string message)
    {
        var browser = await SignedIn();

        var response = await Post(browser, "/budget/regel", With(Fields(0, "10", "2027-03-01"), ("Every", every), ("Unit", unit)));

        Assert.Contains(message, await Html(response));
        Assert.Empty(Store.Lines());
    }

    [Theory]
    [InlineData("2027-07-01", "June 2027 Joint: € 20,00 per month € 20,00 more See March 2027")]
    [InlineData("2027-02-01", "January 2027 Joint: € 0,00 per month € 20,00 less See February 2027")]
    public async Task A_stop_date_that_moves_shows_the_last_month_and_the_first_month_that_differs(string to, string shown)
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);

        var page = await Stopped(browser, id, to);

        Assert.Equal(DateOnly.Parse(to, CultureInfo.InvariantCulture), Assert.Single(Store.Lines()).StoppedFrom);
        Assert.Equal($"Stopped: Water € 20,00 per month Last month: {shown}", Message(page));
    }

    [Theory]
    [InlineData("2027-02-28", "The line starts on 1 March 2027. Choose that date or a later one.")]
    [InlineData("2027-07-01", "The line already stops on that date.")]
    public async Task A_stop_date_that_cannot_be_used_says_why(string date, string message)
    {
        var browser = await SignedIn();
        var id = Add(20, new DateOnly(2027, 3, 1));
        Store.StopLine(id, new DateOnly(2027, 7, 1), User);
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}?handler=Stop", ("Seen", $"{Seen(id)}"), ("StopFrom", date));

        Assert.Contains($"<p class=\"error\">{message}", await Html(response));
        Assert.Equal(new DateOnly(2027, 7, 1), Assert.Single(Store.Lines()).StoppedFrom);
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task A_line_added_by_mistake_can_be_stopped_on_its_start_date()
    {
        var browser = await SignedIn();
        var start = new DateOnly(2027, 3, 1);
        var id = Add(20, start);

        var page = await Stopped(browser, id, "2027-03-01");

        var line = Assert.Single(Store.Lines());
        Assert.Equal(start, line.StoppedFrom);
        Assert.Null(line.On(start));
        Assert.Equal(
            "Stopped: Water € 20,00 per month It never counts Joint: € 0,00 per month € 20,00 less See March 2027",
            Message(page));
    }

    [Fact]
    public async Task A_stale_stop_form_stops_nothing()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var seen = Seen(id);
        Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, new DateOnly(2000, 1, 1)), null, User);

        var response = await Post(browser, $"/budget/regel/{id}?handler=Stop", ("Seen", $"{seen}"), ("StopFrom", "2027-03-01"));
        var page = await Html(response);

        Assert.Contains("Sam changed this line while you were busy. Nothing is saved.", page);
        Assert.Contains("name=\"StopFrom\" value=\"2027-03-01\"", page);
        Assert.DoesNotContain("You emptied the part", page);
        Assert.DoesNotContain("You entered this as “Every”", page);
        Assert.Null(Assert.Single(Store.Lines()).StoppedFrom);
    }

    [Theory]
    [InlineData("20", "Nothing changed")]
    [InlineData("abc", "This is not an amount.")]
    public async Task The_stop_date_stays_filled_in_after_the_other_form_is_shown_again(string amount, string message)
    {
        var browser = await SignedIn();
        var id = Add(20);

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), amount, "2027-03-01"));
        var page = await Html(response);

        var next = BudgetForms.Input(BudgetForms.FirstOfNextMonth(TimeProvider.System));
        Assert.Contains(message, page);
        Assert.Contains($"name=\"StopFrom\" value=\"{next}\"", page);
    }

    [Fact]
    public async Task A_stale_form_repeats_the_typed_group_part_and_rhythm()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var seen = Seen(id);
        Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, new DateOnly(2000, 1, 1)), null, User);

        var response = await Post(browser, $"/budget/regel/{id}", With(Fields(seen, "40", "2027-03-01"),
            ("Group", "Huis"), ("Part", "Vastrecht"), ("Every", "2"), ("Unit", "weeks")));
        var page = await Html(response);

        Assert.Contains("You entered this group: “Huis”.", page);
        Assert.Contains("You entered this part: “Vastrecht”.", page);
        Assert.Contains("You entered this as “Every”: “2”, with weeks as the period.", page);
    }

    [Fact]
    public async Task A_new_line_that_is_sent_twice_is_added_once()
    {
        var browser = await SignedIn();
        var fields = Fields(0, "10", "2027-03-01");

        var first = await Saved(browser, "/budget/regel", fields);
        var second = await Saved(browser, "/budget/regel", fields);

        Assert.Single(Store.Lines());
        Assert.Single(Store.Changes());
        Assert.Contains("€ 10,00 more", Message(first));
        Assert.Equal(Message(first), Message(second));
    }

    [Fact]
    public async Task A_new_line_form_remembers_the_last_change_so_the_same_line_can_be_added_on_purpose()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Page(browser, "/budget/regel");

        Assert.Contains($"name=\"Seen\" value=\"{Seen(id)}\"", page);
    }

    [Theory]
    [InlineData("joint", "Alex", "Alex")]
    [InlineData("Robin", " Alex ", "Alex")]
    [InlineData("Robin", "gezamenlijk", "joint")]
    [InlineData("Robin", "Joint", "joint")]
    [InlineData("joint", "ROBIN", "Robin")]
    [InlineData("Robin", "", "Robin")]
    public async Task A_typed_owner_of_a_line_goes_before_the_chosen_one(string chosen, string typed, string owner)
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);
        var id = Add(10);

        await Post(browser, $"/budget/regel/{id}?handler=Correct",
            Correction(Seen(id), "Bill", chosen, newOwner: typed));

        Assert.Equal(owner, Assert.Single(Store.Lines()).Owner);
    }

    [Theory]
    [InlineData("", "Alex", "Alex")]
    [InlineData("Robin", "Alex", "Alex")]
    [InlineData("", "robin", "Robin")]
    public async Task A_typed_owner_of_an_income_goes_before_the_chosen_one(string chosen, string typed, string owner)
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);

        await Saved(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", chosen), ("NewOwner", typed),
            ("Amount", "100"), ("From", "2027-03-01"));

        Assert.Equal(owner, Store.Incomes()[^1].Owner);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Robin", "Gezamenlijk")]
    [InlineData("", "Joint")]
    public async Task An_income_without_a_person_is_refused(string chosen, string typed)
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);

        var response = await Post(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", chosen),
            ("NewOwner", typed), ("Amount", "100"), ("From", "2027-03-01"));

        Assert.Contains("<p class=\"error\">Choose whose income it is.", await Html(response));
        Assert.Single(Store.Incomes());
    }

    [Fact]
    public async Task A_wrong_kind_is_corrected_without_stopping_the_line_and_is_in_the_history_with_name_and_date()
    {
        var browser = await SignedIn();
        var id = AddSaving();

        var page = await Corrected(browser, id, Correction(Seen(id), "Reserve", "joint", note: "Typed wrong"));

        var line = Assert.Single(Store.Lines());
        Assert.Equal((id, LineKind.Reserve), (line.Id, line.Kind));
        Assert.Null(line.StoppedFrom);
        Assert.Contains("Kind: Saving → Stop saving, also for the past.", page);
        var today = Dutch.Date(BudgetForms.Today(TimeProvider.System));
        Assert.Contains($"{today}, Sam: Kind: Saving → Stop saving. Note: Typed wrong", page);
        Assert.Contains("Line added: € 10,00 per month", page);
        Assert.Contains("This also changes the past: use it to correct a mistake.", page);
        var history = await Page(browser, $"/budget/geschiedenis?regel={id}");
        Assert.Contains("Water. Kind: Saving → Stop saving. “Typed wrong”", history);
    }

    [Fact]
    public async Task A_line_that_moves_to_a_person_changes_both_totals_by_the_same_amount()
    {
        var browser = await SignedIn();
        var id = AddSaving();

        var page = await Corrected(browser, id, Correction(Seen(id), "Saving", "joint", newOwner: "Kim"));

        Assert.Equal("Kim", Assert.Single(Store.Lines()).Owner);
        Assert.Contains("Owner: Joint → Kim, also for the past.", page);
        Assert.Contains("<bdi>Joint</bdi></span><span class=\"n\">€ 0,00</span><span class=\"n\">-€ 10,00</span>", page);
        Assert.Contains("<bdi>Kim</bdi></span><span class=\"n\">€ 10,00</span><span class=\"n\">+€ 10,00</span>", page);
    }

    [Fact]
    public async Task A_new_owner_is_asked_first_when_payments_are_on_the_line()
    {
        var browser = await SignedIn();
        var id = AddSaving();
        Pay(id);
        var seen = Seen(id);

        var asked = await Html(await Post(browser, $"/budget/regel/{id}?handler=Correct",
            Correction(seen, "Saving", "joint", newOwner: "Kim")));

        Assert.Contains("1 payment stays on this line and moves with it.", asked);
        Assert.Contains("name=\"Confirmed\" value=\"Kim\">Move to Kim</button>", asked);
        Assert.Equal(BudgetView.Joint, Assert.Single(Store.Lines()).Owner);
        Assert.Equal(seen, Seen(id));

        await Corrected(browser, id, [.. Correction(seen, "Saving", "joint", newOwner: "Kim"), ("Confirmed", "Kim")]);

        Assert.Equal("Kim", Assert.Single(Store.Lines()).Owner);
        var payment = Assert.Single(_host.Services.GetRequiredService<TransactionStore>().Payments());
        Assert.Equal(id, Assert.Single(payment.Parts).LineId);
    }

    [Fact]
    public async Task A_correction_without_a_change_says_that_nothing_is_saved()
    {
        var browser = await SignedIn();
        var id = AddSaving();
        var seen = Seen(id);

        var page = await Html(await Post(browser, $"/budget/regel/{id}?handler=Correct", Correction(seen, "Saving", "joint")));

        Assert.Contains("Nothing changed, so nothing is saved.", page);
        Assert.Equal(seen, Seen(id));
    }

    [Theory]
    [InlineData("Kind", "Gift", "Choose a kind.")]
    [InlineData("Owner", "", "Choose whose line it is.")]
    public async Task A_wrong_correction_saves_nothing(string field, string value, string message)
    {
        var browser = await SignedIn();
        var id = AddSaving();
        var seen = Seen(id);

        var page = await Html(await Post(browser, $"/budget/regel/{id}?handler=Correct",
            With(Correction(seen, "Reserve", "joint"), (field, value))));

        Assert.Contains($"<p class=\"error\">{message}", page);
        Assert.Equal(seen, Seen(id));
    }

    [Fact]
    public async Task A_stale_correction_saves_nothing_and_says_what_was_chosen()
    {
        var browser = await SignedIn();
        var id = AddSaving();
        var seen = Seen(id);
        Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, new DateOnly(2000, 1, 1)), null, User);

        var page = await Html(await Post(browser, $"/budget/regel/{id}?handler=Correct", Correction(seen, "Reserve", "joint")));

        Assert.Contains("Sam changed this line while you were busy. Nothing is saved.", page);
        Assert.Contains("You chose this kind: Stop saving.", page);
        Assert.Equal(LineKind.Saving, Assert.Single(Store.Lines()).Kind);
    }

    private long AddSaving() => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", "Water", null, LineKind.Saving, new AmountVersion(10, Rhythm.Monthly, null)),
        User);

    private void Pay(long line)
    {
        var transactions = _host.Services.GetRequiredService<TransactionStore>();
        transactions.AddAccount("NL00TEST0123456789", "Joint account", AccountKind.Joint, BudgetView.Joint);
        var added = transactions.Import(
            [new BankTransaction("NL00TEST0123456789", "1", new DateOnly(2026, 12, 1), -10m, "NL00TEST0000000002",
                "Water company", "Transfer", "Water", null, null)],
            "sample.csv", User).Added;
        transactions.Place(Assert.Single(added).Id, new Placement.OnLines([(line, -10m)]), new PlacedBy.Person(User));
    }

    private Task<string> Corrected(HttpClient browser, long id, (string Name, string Value)[] fields) =>
        Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Correct", fields);

    private static (string Name, string Value)[] Correction(
        long seen, string kind, string owner, string newOwner = "", string note = "") =>
        [("Seen", $"{seen}"), ("Kind", kind), ("Owner", owner), ("NewOwner", newOwner), ("CorrectNote", note)];

    [Fact]
    public async Task A_new_yearly_amount_shows_four_amounts_and_three_lines()
    {
        var browser = await SignedIn();
        var id = Add(385, rhythm: Rhythm.Yearly);

        var page = await Saved(browser, $"/budget/regel/{id}",
            With(Fields(Seen(id), "400", "2027-01-01"), ("Unit", "years")));

        Assert.Equal(
            "Saved: Water € 385,00 → € 400,00 per year From 1 January 2027 Joint: € 33,33 per month € 1,25 more See January 2027 Undo",
            Message(page));
        Assert.Equal(3, Regex.Count(page[..page.IndexOf("<div class=\"effect\">", StringComparison.Ordinal)]
            .Split("<section class=\"saved stays\"")[1], "<p\\b"));
        Assert.Contains("href=\"/budget?van=joint&datum=2027-01-01\">See January 2027</a>", page);
    }

    [Fact]
    public async Task A_new_amount_and_rhythm_shows_both_rhythms()
    {
        var browser = await SignedIn();
        var id = Add(10);

        var page = await Saved(browser, $"/budget/regel/{id}",
            With(Fields(Seen(id), "120", "2027-01-01"), ("Unit", "years")));

        Assert.Equal(
            "Saved: Water € 10,00 per month → € 120,00 per year From 1 January 2027 " +
            "Joint: € 10,00 per month No difference See January 2027 Undo", Message(page));
    }

    [Theory]
    [InlineData("400")]
    [InlineData("400,50")]
    [InlineData("1.234,50")]
    public async Task An_amount_with_one_reading_is_not_repeated(string amount)
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), amount, "2027-01-01"));

        Assert.DoesNotContain("You typed", page);
        Assert.DoesNotContain("I meant", page);
    }

    [Fact]
    public async Task An_amount_with_two_readings_links_to_a_filled_form_that_saves_nothing()
    {
        var browser = await SignedIn();
        var id = Add(96);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "1.234", "2027-03-01"));
        var changes = Store.Changes().Count;
        var link = $"/budget/regel/{id}?bedrag=1%2C23&vanaf=2027-03-01";
        var form = await Page(browser, link);

        Assert.Contains("From 1 March 2027 You typed 1.234. I meant € 1,23", Message(page));
        Assert.Contains($"href=\"{link}\">I meant € 1,23</a>", page);
        Assert.Contains("name=\"Amount\" value=\"1,23\"", form);
        Assert.Contains("name=\"From\" value=\"2027-03-01\"", form);
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task An_income_with_two_readings_links_to_a_filled_form_that_saves_nothing()
    {
        var browser = await SignedIn();

        var page = await Saved(browser, "/budget/inkomen", ("Seen", "0"), ("NewOwner", "Robin"),
            ("Amount", "1.234"), ("From", "2027-03-01"));
        var link = "/budget/inkomen?van=Robin&bedrag=1%2C23&vanaf=2027-03-01";
        var form = await Page(browser, link);

        Assert.Equal(
            "Added: Income of Robin € 1.234,00 per month From 1 March 2027 You typed 1.234. I meant € 1,23 " +
            "Total income: € 1.234,00 per month € 1.234,00 more See March 2027", Message(page));
        Assert.Contains($"href=\"{link}\">I meant € 1,23</a>", page);
        Assert.Contains("name=\"Amount\" value=\"1,23\"", form);
        Assert.Contains("name=\"From\" value=\"2027-03-01\"", form);
        Assert.Contains("<option value=\"Robin\" selected=\"selected\">", form);
        Assert.Single(Store.Incomes());
    }

    [Fact]
    public async Task A_new_group_alone_says_where_the_line_is_now()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}",
            With(Fields(Seen(id), "20", "2027-03-01"), ("Group", "Huis")));

        Assert.Equal("Saved: Water is now in the group Huis", Message(page));
    }

    [Fact]
    public async Task A_new_name_and_group_in_one_save_say_both()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}",
            With(Fields(Seen(id), "20", "2027-03-01", name: "Drinkwater"), ("Group", "Huis")));

        Assert.Equal("Saved: Water is now called Drinkwater In the group Huis now", Message(page));
        Assert.Single(Assert.Single(Store.Lines()).Versions);
    }

    [Fact]
    public async Task A_name_with_html_is_shown_as_text()
    {
        var browser = await SignedIn();

        var response = await Post(browser, "/budget/regel", Fields(0, "10", "2027-03-01", name: "<b>Water</b>"));
        var page = await browser.GetStringAsync(response.Headers.Location);

        Assert.Contains("Added: &lt;b&gt;Water&lt;/b&gt;</p>", page);
        Assert.DoesNotContain("<b>Water", page);
    }

    private static string Message(string page)
    {
        var section = Regex.Match(page, "<section class=\"saved(?: stays)?\" role=\"status\">(.*?)</section>", RegexOptions.Singleline);
        Assert.True(section.Success, "The page has no message.");
        var text = Regex.Replace(section.Groups[1].Value, "<input[^>]*>|</?(small|s|strong|a|button|form)\\b[^>]*>", "");
        return Regex.Replace(Regex.Replace(text, "<[^>]*(>|$)", " "), "\\s+", " ").Trim();
    }

    private static (string Name, string Value)[] With(
        (string Name, string Value)[] fields, params (string Name, string Value)[] changed) =>
        [.. fields.Where(field => changed.All(other => other.Name != field.Name)), .. changed];

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private Task<string> Stopped(HttpClient browser, long id, string from) =>
        Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Stop", ("Seen", $"{Seen(id)}"), ("StopFrom", from));

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(decimal amount, DateOnly? from = null, Rhythm? rhythm = null) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", "Water", null, LineKind.Bill,
            new AmountVersion(amount, rhythm ?? Rhythm.Monthly, from)),
        User);

    private long Seen(long id) => Store.Changes().Where(change => change.LineId == id).Max(change => change.Id);

    private long LastIncome() => Store.Changes().Where(change => change.Kind == ChangeKind.IncomeAdded).Max(change => change.Id);

    private static (string Name, string Value)[] Fields(
        long seen, string amount, string from, string name = "Water", string note = "") =>
    [
        ("Seen", $"{seen}"), ("Amount", amount), ("Every", "1"), ("Unit", "months"), ("Kind", "Bill"), ("Group", "Wonen"),
        ("Name", name), ("Owner", "joint"), ("From", from), ("Note", note),
    ];

    private static Task<HttpResponseMessage> Post(HttpClient browser, string path, params (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, "/budget/regel", path, fields);

    private static Task<string> Saved(HttpClient browser, string path, params (string Name, string Value)[] fields) =>
        Saved(browser, path, path, fields);

    private static async Task<string> Saved(
        HttpClient browser, string page, string action, params (string Name, string Value)[] fields)
    {
        var response = await TemporaryHost.Submit(browser, page, action, fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Page(browser, response.Headers.Location!.ToString());
    }

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _host.Services.GetRequiredService<Users>().Rename(User, "Sam");
        return browser;
    }
}
