using System.Globalization;
using System.Net;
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
        Assert.Contains("Regel toevoegen", page);
        Assert.DoesNotContain("Stop de regel", page);
    }

    [Fact]
    public async Task A_new_line_is_saved_and_the_message_shows_how_the_amount_was_read()
    {
        var browser = await SignedIn();

        var page = await Saved(browser, "/budget/regel", Fields(0, "1.234", "2027-03-01", note: "Nieuw contract"));

        var line = Assert.Single(Store.Lines());
        Assert.Equal(1234m, line.On(new DateOnly(2027, 3, 1))!.Amount);
        Assert.Null(line.On(new DateOnly(2027, 2, 28)));
        Assert.Contains("Je typte “1.234”. Gelezen als € 1.234,00 per maand.", page);
        Assert.Contains("Verschil voor deze regel: +€ 1.234,00 per maand, +€ 14.808,00 per jaar.", page);
        Assert.Contains("Verschil voor het totaal (Gezamenlijk): +€ 1.234,00 per maand", page);
        Assert.Contains("Regel toegevoegd: € 1.234,00 per maand, vanaf 1 March 2027. Notitie: Nieuw contract", page);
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
            $"{today}, Sam: Bedrag: € 20,00 per maand → € 35,50 per maand, vanaf 1 March 2027. Notitie: Hoger tarief", page);
        Assert.Contains("Dit verandert de periode vanaf 1 March 2027.", page);
        Assert.Contains("Verschil voor deze regel: +€ 15,50 per maand, +€ 186,00 per jaar.", page);
        Assert.Contains("Het totaal is dan € 35,50 per maand, € 426,00 per jaar.", page);
    }

    [Fact]
    public async Task A_date_before_the_last_version_says_which_period_changes()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.ChangeAmount(id, new AmountVersion(50, Rhythm.Monthly, new DateOnly(2027, 7, 1)), null, User);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "10", "2027-03-01"));

        Assert.Contains("Dit verandert de periode van 1 March 2027 tot en met 30 June 2027.", page);
        Assert.Contains("Vanaf 1 July 2027 geldt € 50,00 per maand.", page);
        Assert.Contains("Verschil voor deze regel: -€ 10,00 per maand, -€ 120,00 per jaar.", page);
    }

    [Theory]
    [InlineData("abc", "Dit is geen bedrag.")]
    [InlineData("-5", "Een bedrag kan niet onder nul zijn.")]
    [InlineData("", "Vul een bedrag in.")]
    [InlineData("12,345", "Dit is geen bedrag.")]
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
    [InlineData("Every", "0", "Vul een heel getal in van 1 tot en met 600.")]
    [InlineData("From", "1-3-2027", "Vul een geldige datum in.")]
    [InlineData("Group", " ", "Vul een groep in.")]
    [InlineData("Name", "", "Vul een naam in.")]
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

        Assert.Contains("Sam heeft deze regel gewijzigd terwijl je bezig was. Er is niets opgeslagen.", page);
        Assert.Contains("name=\"Amount\" value=\"30,00\"", page);
        Assert.Contains("Je had als bedrag ingevuld: “40”.", page);
        Assert.Contains($"name=\"Seen\" value=\"{Seen(id)}\"", page);
        Assert.Equal(30m, Assert.Single(Store.Lines()).On(new DateOnly(2027, 3, 1))!.Amount);
    }

    [Fact]
    public async Task A_new_name_alone_adds_no_amount()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "20,00", "2027-03-01", name: "Drinkwater"));

        Assert.Contains("De naam is aangepast, ook voor eerdere datums.", page);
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
        Assert.Contains($"{today}, Sam: Naam: Wonen / Water → Wonen / Drinkwater. Notitie: Andere leverancier", page);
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
        Assert.Contains($"{today}, Sam: Naam: Wonen / Water → Wonen / Drinkwater. Notitie: Andere leverancier", page);
        Assert.Contains(
            $"{today}, Sam: Bedrag: € 20,00 per maand → € 25,00 per maand, vanaf 1 March 2027. Notitie: Andere leverancier", page);
    }

    [Theory]
    [InlineData("Group", 100)]
    [InlineData("Name", 100)]
    [InlineData("Part", 100)]
    [InlineData("NewOwner", 100)]
    [InlineData("Note", 500)]
    public async Task A_text_that_is_too_long_on_the_line_form_saves_nothing(string field, int most)
    {
        var browser = await SignedIn();

        var response = await Post(browser, "/budget/regel",
            With(Fields(0, "10", "2027-03-01"), (field, new string('a', most + 1))));

        Assert.Contains($"<p class=\"error\">Gebruik hooguit {most} tekens.", await Html(response));
        Assert.Empty(Store.Changes());
    }

    [Fact]
    public async Task A_note_that_is_too_long_on_the_stop_form_stops_nothing()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var response = await Post(browser, $"/budget/regel/{id}?handler=Stop", ("Seen", $"{Seen(id)}"),
            ("StopFrom", "2027-03-01"), ("StopNote", new string('a', 501)));

        Assert.Contains("<p class=\"error\">Gebruik hooguit 500 tekens.", await Html(response));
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

        Assert.Contains($"<p class=\"error\">Gebruik hooguit {most} tekens.", await Html(response));
        Assert.Empty(Store.Incomes());
    }

    [Fact]
    public async Task A_form_without_a_change_says_that_nothing_is_saved()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), "20", "2027-03-01"));

        Assert.Contains("Er is niets veranderd", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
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
        Assert.Contains("Verschil voor deze regel: -€ 20,00 per maand, -€ 240,00 per jaar.", page);
        Assert.Contains("Stopt vanaf 1 March 2027. Notitie: Opgezegd", page);
    }

    [Fact]
    public async Task A_new_amount_after_the_stop_date_is_refused_at_the_date()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), "25", "2027-04-01"));

        Assert.Contains("Een nieuw bedrag moet eerder beginnen.",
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
        Assert.Contains("De pagina was verlopen. Er is niets opgeslagen.", WebUtility.HtmlDecode(page));
        Assert.Empty(Store.Changes());
    }

    [Fact]
    public async Task A_line_that_does_not_exist_says_so()
    {
        var browser = await SignedIn();

        var response = await browser.GetAsync("/budget/regel/99");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Deze budgetregel bestaat niet.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_income_is_saved_from_a_date_with_the_difference_and_the_note()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);
        Store.AddIncome(new Income("Kim", 2000, null), User);

        var page = await Saved(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "3.250,00"), ("From", "2027-03-01"), ("Note", "Loonsverhoging"));

        Assert.Contains("Gelezen als € 3.250,00 per maand.", page);
        Assert.Contains("Verschil voor Robin: +€ 250,00 per maand, +€ 3.000,00 per jaar.", page);
        Assert.Contains("Het totale inkomen is dan € 5.250,00 per maand", page);
        Assert.Contains("vanaf 1 March 2027. Notitie: Loonsverhoging", page);
    }

    [Fact]
    public async Task An_income_before_a_corrected_one_names_the_corrected_amount()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3100, new DateOnly(2027, 7, 1)), User);
        Store.AddIncome(new Income("Robin", 3200, new DateOnly(2027, 7, 1)), User);

        var page = await Saved(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "3000"), ("From", "2027-03-01"));

        Assert.Contains("Vanaf 1 July 2027 geldt € 3.200,00 per maand.", page);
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
        Assert.Contains("Dit is geen bedrag.", wrongPage);
        Assert.Contains("name=\"Amount\" value=\"abc\"", wrongPage);
        var stalePage = WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync());
        Assert.Contains("Sam heeft een inkomen gewijzigd terwijl je bezig was.", stalePage);
        Assert.Contains("€ 3.000,00 per maand", stalePage);
        Assert.Single(Store.Incomes());
    }

    [Theory]
    [InlineData("2", "years", 24, 0, "2", "years", "elke 24 maanden")]
    [InlineData("50", "years", 600, 0, "50", "years", "elke 600 maanden")]
    [InlineData("24", "months", 24, 0, "2", "years", "elke 24 maanden")]
    [InlineData("4", "weeks", 0, 4, "4", "weeks", "elke 4 weken")]
    [InlineData("600", "weeks", 0, 600, "600", "weeks", "elke 600 weken")]
    public async Task A_rhythm_in_years_or_weeks_is_saved_and_shown_again(
        string every, string unit, int months, int weeks, string shownEvery, string shownUnit, string read)
    {
        var browser = await SignedIn();

        var page = await Saved(browser, "/budget/regel", With(Fields(0, "10", "2027-03-01"), ("Every", every), ("Unit", unit)));

        var line = Assert.Single(Store.Lines());
        var rhythm = Assert.Single(line.Versions).Rhythm;
        Assert.Equal((months, weeks), (rhythm.Months, rhythm.Weeks));
        Assert.Contains($"Gelezen als € 10,00 {read}.", page);
        Assert.Contains($"name=\"Every\" value=\"{shownEvery}\"", page);
        Assert.Contains($"<option value=\"{shownUnit}\" selected=\"selected\">", page);
    }

    [Theory]
    [InlineData("51", "years", "Vul een heel getal in van 1 tot en met 50.")]
    [InlineData("601", "weeks", "Vul een heel getal in van 1 tot en met 600.")]
    [InlineData("1", "days", "Kies maanden, weken of jaren.")]
    public async Task A_rhythm_out_of_range_saves_nothing(string every, string unit, string message)
    {
        var browser = await SignedIn();

        var response = await Post(browser, "/budget/regel", With(Fields(0, "10", "2027-03-01"), ("Every", every), ("Unit", unit)));

        Assert.Contains(message, await Html(response));
        Assert.Empty(Store.Lines());
    }

    [Theory]
    [InlineData("2027-07-01", "van 1 March 2027 tot en met 30 June 2027", "+€ 20,00 per maand, +€ 240,00 per jaar")]
    [InlineData("2027-02-01", "van 1 February 2027 tot en met 28 February 2027", "-€ 20,00 per maand, -€ 240,00 per jaar")]
    public async Task A_stop_date_that_moves_changes_the_period_between_the_two_dates(string to, string period, string difference)
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);

        var page = await Stopped(browser, id, to);

        Assert.Equal(DateOnly.Parse(to, CultureInfo.InvariantCulture), Assert.Single(Store.Lines()).StoppedFrom);
        Assert.Contains($"Dit verandert de periode {period}.", page);
        Assert.Contains($"Verschil voor deze regel: {difference}.", page);
    }

    [Theory]
    [InlineData("2027-02-28", "De regel begint op 1 March 2027. Kies die datum of een latere.")]
    [InlineData("2027-07-01", "De regel stopt al op die datum.")]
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
        Assert.Contains("Dit verandert de periode vanaf 1 March 2027.", page);
        Assert.Contains("Het totaal is dan € 0,00 per maand", page);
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

        Assert.Contains("Sam heeft deze regel gewijzigd terwijl je bezig was. Er is niets opgeslagen.", page);
        Assert.Contains("name=\"StopFrom\" value=\"2027-03-01\"", page);
        Assert.DoesNotContain("Je had het onderdeel", page);
        Assert.DoesNotContain("Je had als “Elke”", page);
        Assert.Null(Assert.Single(Store.Lines()).StoppedFrom);
    }

    [Theory]
    [InlineData("20", "Er is niets veranderd")]
    [InlineData("abc", "Dit is geen bedrag.")]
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

        Assert.Contains("Je had als groep ingevuld: “Huis”.", page);
        Assert.Contains("Je had als onderdeel ingevuld: “Vastrecht”.", page);
        Assert.Contains("Je had als “Elke” ingevuld: “2”, met als periode weken.", page);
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
        Assert.Contains("Verschil voor deze regel: +€ 10,00 per maand", first);
        Assert.Contains("Verschil voor deze regel: +€ 10,00 per maand", second);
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
    [InlineData("joint", "ROBIN", "Robin")]
    [InlineData("Robin", "", "Robin")]
    public async Task A_typed_owner_of_a_line_goes_before_the_chosen_one(string chosen, string typed, string owner)
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);

        await Saved(browser, "/budget/regel", With(Fields(0, "10", "2027-03-01"), ("Owner", chosen), ("NewOwner", typed)));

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
    public async Task An_income_without_a_person_is_refused(string chosen, string typed)
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);

        var response = await Post(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", chosen),
            ("NewOwner", typed), ("Amount", "100"), ("From", "2027-03-01"));

        Assert.Contains("<p class=\"error\">Kies van wie het inkomen is.", await Html(response));
        Assert.Single(Store.Incomes());
    }

    private static (string Name, string Value)[] With(
        (string Name, string Value)[] fields, params (string Name, string Value)[] changed) =>
        [.. fields.Where(field => changed.All(other => other.Name != field.Name)), .. changed];

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private Task<string> Stopped(HttpClient browser, long id, string from) =>
        Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Stop", ("Seen", $"{Seen(id)}"), ("StopFrom", from));

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(decimal amount, DateOnly? from = null) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", "Water", null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, from)),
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
