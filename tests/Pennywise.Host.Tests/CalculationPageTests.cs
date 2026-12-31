using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Host.Pages.Budget;

namespace Pennywise.Host.Tests;

public sealed class CalculationPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Kilometres = "Kilometres a year";

    private static readonly DateOnly December = new(2026, 12, 31);
    private static readonly DateOnly January = new(2027, 1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly (string Price, string Quantity, string PerUnit)[] PowerAndGas =
    [
        ("0,25", "", ""), ("0,62", "", ""), ("1,21", "1.100", ""), ("0,25", "", ""), ("1,20", "", ""),
        ("0,27", "2.400", ""), ("-0,06", "1.500", ""), ("0,30", "", ""), ("-1,45", "", ""),
    ];

    private static readonly (string Price, string Quantity, string PerUnit)[] Water =
        [("60", "", ""), ("1,50", "100", ""), ("9", "", "")];

    private static readonly (string Price, string Quantity, string PerUnit)[] Car =
        [("41,50", "", ""), ("32", "", ""), ("450", "", ""), ("1,95", "", "18"), ("320", "", "40.000")];

    private readonly Clock _clock = new();
    private readonly TemporaryHost _host = new();

    public CalculationPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task A_line_without_a_calculation_offers_the_four_templates()
    {
        var browser = await SignedIn();
        var id = Add("Power and gas", 201.50m);

        var page = await Page(browser, Address(id));

        Assert.Equal(["Power and gas", "Water", "Car per kilometre", "Own rows"],
            Regex.Matches(page, "\\?template=[^\"]+\">([^<]+)</a>").Select(match => match.Groups[1].Value));
        Assert.DoesNotContain("Use in the budget", page);
        Assert.Contains($"href=\"/budget/regel/{id}/berekening\">How is this calculated?</a>",
            await Page(browser, $"/budget/regel/{id}"));
    }

    [Fact]
    public async Task Power_and_gas_used_from_1_January_gives_the_line_the_new_amount_and_December_keeps_the_old_one()
    {
        var browser = await SignedIn();
        var id = Add("Power and gas", 201.50m);

        var page = await Follow(browser, await Use(browser, id, "Power and gas", PowerAndGas));

        Assert.Equal(193.00m, Line(id).On(January)!.Amount);
        Assert.Equal(201.50m, Line(id).On(December)!.Amount);
        Assert.Equal(
            "Saved: Power and gas € 201,50 → € 193,00 per month From 1 January 2027 " +
            "Joint: € 193,00 per month € 8,50 less See January 2027 Undo", Message(page));
        Assert.Contains("<span data-year-total>€ 2.316<small>,05</small></span> per year", page);
        Assert.Contains("In the budget now</a>: € 201<small>,50</small>", page);
    }

    [Theory]
    [InlineData("Water", "228,90")]
    [InlineData("Car per kilometre", "1.913,67")]
    public async Task A_line_for_water_and_for_a_car_is_calculated_from_a_template(string template, string perYear)
    {
        var browser = await SignedIn();
        var id = Add("Line", 10);

        var page = await Follow(browser, template == "Water"
            ? await Use(browser, id, template, Water)
            : await Use(browser, id, template, Car, (Kilometres, "5.000")));

        Assert.Contains($"<span data-year-total>€ {perYear[..^3]}<small>{perYear[^3..]}</small></span>", page);
        Assert.StartsWith("Saved: Line", Message(page));
        Assert.Equal(2, Line(id).Versions.Count);
    }

    [Fact]
    public async Task A_change_of_one_price_keeps_the_other_rows_and_says_how_much_more_per_month()
    {
        var browser = await SignedIn();
        var id = Add("Power and gas", 201.50m);
        await Use(browser, id, "Power and gas", PowerAndGas);
        var before = Stored(id).Rows;

        var fields = await Fields(browser, Address(id));
        fields["Rows[2].Price"] = "1,31";
        var page = await Follow(browser, await Post(browser, id, fields, "use"));

        var after = Stored(id).Rows;
        Assert.Equal(1.31m, after[2].Price);
        Assert.Equal(before.Where((_, index) => index != 2), after.Where((_, index) => index != 2));
        Assert.Contains("Joint: € 202,17 per month € 9,17 more", Message(page));
    }

    [Fact]
    public async Task A_negative_price_and_five_decimals_are_kept_as_typed()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        (string, string, string)[] rows = [("60", "", ""), ("1,23456", "100", ""), ("-0,50", "", "")];

        await Use(browser, id, "Water", rows);
        var page = await Page(browser, Address(id));

        Assert.Equal([60m, 1.23456m, -0.50m], Stored(id).Rows.Select(row => row.Price!.Value));
        Assert.Contains("value=\"1,23456\" data-f=\"price\"", page);
        Assert.Contains("value=\"-0,50\" data-f=\"price\"", page);
    }

    [Fact]
    public async Task A_missing_price_marks_the_row_and_Use_says_which_one_is_missing()
    {
        var browser = await SignedIn();
        var id = Add("Power and gas", 201.50m);
        var rows = PowerAndGas.ToArray();
        rows[2].Price = "";

        var page = await Html(await Use(browser, id, "Power and gas", rows));

        Assert.Contains("Nothing is saved.", page);
        Assert.Contains("<p>Gas, Used: the price is missing.</p>", page);
        Assert.Single(Regex.Matches(page, "data-f=\"price\"[^>]*aria-invalid=\"true\""));
        Assert.Contains("aria-label=\"Used, price\" aria-invalid=\"true\"", page);
        Assert.Contains("<span class=\"short\">no price</span>", page);
        Assert.Single(Line(id).Versions);
    }

    [Fact]
    public async Task Empty_rows_for_solar_panels_are_left_out_of_the_sum_and_kept_for_later()
    {
        var browser = await SignedIn();
        var id = Add("Power and gas", 201.50m);
        var rows = PowerAndGas.ToArray();
        rows[6] = rows[7] = ("", "", "");

        var page = await Follow(browser, await Use(browser, id, "Power and gas", rows));

        Assert.Equal(191.38m, Line(id).On(January)!.Amount);
        Assert.Contains("<span data-year-total>€ 2.296<small>,55</small></span> per year", page);
        Assert.Contains("data-incomplete hidden", page);
        Assert.Equal(PowerAndGas.Length, Stored(id).Rows.Count);
        Assert.Equal((null, null), (Stored(id).Rows[6].Price, Stored(id).Rows[6].Quantity));
        var opened = Parse(await Page(browser, Address(id)));
        Assert.Equal(("", ""), (opened["Rows[6].Price"], opened["Rows[6].Quantity"]));
        Assert.Equal("", opened["Rows[7].Price"]);
    }

    [Fact]
    public async Task A_usage_without_a_price_is_refused_at_that_field_and_everything_typed_stays()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Filled(browser, id, "Water", [("", "", ""), ("", "100", ""), ("", "", "")]);

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("<p>Water, Used: the price is missing.</p>", page);
        Assert.DoesNotContain("Fixed charge: ", page);
        Assert.Matches("aria-label=\"Used, price\" aria-invalid=\"true\" autofocus", page);
        Assert.Single(Regex.Matches(page, " autofocus"));
        Assert.Equal("100", Parse(page)["Rows[1].Quantity"]);
        Assert.Contains("data-incomplete>1 row is not complete</span>", page);
        Assert.Single(Line(id).Versions);
    }

    [Fact]
    public async Task A_row_filled_in_half_is_muted_until_Use_and_the_totals_count_the_complete_rows()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Filled(browser, id, "Water", [("60", "", ""), ("", "100", ""), ("", "", "")]);

        var page = await Html(await Post(browser, id, fields, "calculate"));

        Assert.Contains("<span class=\"muted\">no price</span>", page);
        Assert.DoesNotContain("class=\"short\"", page);
        Assert.DoesNotContain("aria-invalid=\"true\"", page);
        Assert.Contains("<span data-year-total>€ 60<small>,00</small></span>", page);
        Assert.Contains("data-incomplete>1 row is not complete</span>", page);
    }

    [Fact]
    public async Task An_empty_form_has_no_red_and_no_total_and_Use_says_what_to_fill_in()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);

        var opened = await Page(browser, Address(id, "Water"));
        var refused = await Html(await Post(browser, id, await Fields(browser, Address(id, "Water")), "use"));

        Assert.DoesNotContain("class=\"short\"", opened);
        Assert.DoesNotContain("aria-invalid=\"true\"", opened);
        Assert.DoesNotContain("no price", opened);
        Assert.Contains("<span data-year-total>–</span>", opened);
        Assert.Contains("<p>Nothing is filled in yet.", refused);
        Assert.DoesNotContain("class=\"short\"", refused);
        Assert.Matches("aria-label=\"Fixed charge, price\" autofocus", refused);
        Assert.Single(Line(id).Versions);
    }

    [Fact]
    public async Task A_car_with_only_fixed_costs_is_saved_without_kilometres_and_keeps_the_field_for_later()
    {
        var browser = await SignedIn();
        var id = Add("Car", 10);
        (string, string, string)[] rows = [("41,50", "", ""), ("", "", ""), ("", "", ""), ("", "", ""), ("", "", "")];

        await Follow(browser, await Use(browser, id, "Car per kilometre", rows));
        var opened = await Page(browser, Address(id));

        Assert.Equal(41.50m, Line(id).On(January)!.Amount);
        Assert.Empty(Stored(id).Shared);
        Assert.Equal(Kilometres, Stored(id).Rows[3].SharedName);
        Assert.Matches($"<label class=\"shared\">{Kilometres}<input [^>]*name=\"Shared\\[0\\]\\.Value\"", opened);
        Assert.Equal("", Parse(opened)["Shared[0].Value"]);
        Assert.DoesNotContain("aria-invalid=\"true\"", opened);
    }

    [Fact]
    public async Task Use_with_only_the_kilometres_typed_goes_to_the_first_empty_field()
    {
        var browser = await SignedIn();
        var id = Add("Car", 10);
        var fields = await Fields(browser, Address(id, "Car per kilometre"));
        fields["Shared[0].Value"] = "5.000";

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("<p>Nothing is filled in yet.", page);
        Assert.Matches("aria-label=\"Insurance, price\" autofocus", page);
        Assert.Single(Regex.Matches(page, " autofocus"));
    }

    [Theory]
    [InlineData("abc", "", "Water, Fixed charge: this is not a number.")]
    [InlineData("-700", "", "The total is below zero.")]
    [InlineData("60", "2020-01-01", "The line starts on 1 January 2026.")]
    public async Task A_calculation_that_cannot_be_used_says_why_and_saves_nothing(string price, string from, string message)
    {
        var browser = await SignedIn();
        var id = Add("Water", 10, new DateOnly(2026, 1, 1));
        var fields = await Filled(browser, id, "Water", Water);
        fields["Rows[0].Price"] = price;
        if (from.Length > 0)
            fields["From"] = from;

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains(message, page);
        Assert.Contains($"name=\"Rows[0].Price\" inputmode=\"text\" autocomplete=\"off\" value=\"{price}\"", page);
        Assert.Single(Line(id).Versions);
    }

    [Theory]
    [InlineData("Rows[0].Name", "", "Give each row of Water a name.")]
    [InlineData("From", "", "Counts from: enter a valid date.")]
    [InlineData("From", "2027-13-01", "Counts from: enter a valid date.")]
    [InlineData("Rows[0].Price", "999.999.999", "These numbers are too large to add up.")]
    public async Task Use_refuses_a_missing_name_a_bad_date_and_a_total_that_is_too_large(
        string field, string value, string message)
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Filled(browser, id, "Water", Water);
        fields[field] = value;

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("Nothing is saved.", page);
        Assert.Contains($"<p>{message}</p>", page);
        Assert.Equal(value, Parse(page)[field]);
        Assert.Equal("1,50", Parse(page)["Rows[1].Price"]);
        Assert.Single(Line(id).Versions);
        Assert.Null(Store.LastCalculationOf(id));
    }

    [Fact]
    public async Task Use_without_a_row_asks_for_one()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Fields(browser, Address(id, "Own rows"));
        fields["From"] = "2027-07-01";
        fields["New.Name"] = "Meter";

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("<p>Add a row first.</p>", page);
        Assert.Equal(("2027-07-01", "Meter"), (Parse(page)["From"], Parse(page)["New.Name"]));
        Assert.Single(Line(id).Versions);
        Assert.Null(Store.LastCalculationOf(id));
    }

    [Fact]
    public async Task Use_refuses_numbers_that_cannot_be_added_up()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Fields(browser, Address(id, "Own rows"));
        for (var index = 0; index < 4; index++)
        {
            fields[$"Rows[{index}].Block"] = "Costs";
            fields[$"Rows[{index}].Name"] = $"Row {index}";
            fields[$"Rows[{index}].Kind"] = index == 0 ? "PerMonth" : "Percent";
            fields[$"Rows[{index}].Price"] = "999.999.999";
        }

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("<p>These numbers are too large to add up.</p>", page);
        Assert.DoesNotContain("Nothing is filled in yet", page);
        Assert.All(Enumerable.Range(0, 4), index => Assert.Equal("999.999.999", Parse(page)[$"Rows[{index}].Price"]));
        Assert.Single(Line(id).Versions);
        Assert.Null(Store.LastCalculationOf(id));
    }

    [Fact]
    public async Task A_row_is_added_in_words_renamed_moved_and_taken_away_without_script()
    {
        var browser = await SignedIn();
        var id = Add("Car", 10);
        var empty = await Page(browser, Address(id, "Own rows"));
        Assert.Matches("every day</option>.*every month</option>.*every year</option>.*per unit used</option>.*" +
            "per kilometre driven</option>.*wears out after</option>.*percentage</option>",
            empty.ReplaceLineEndings(" "));
        var fields = await Fields(browser, Address(id, "Own rows"));

        fields = await Added(browser, id, fields, "Insurance", "PerMonth");
        fields = await Added(browser, id, fields, "Tyres", "Wear");
        Assert.Equal(Kilometres, fields["Shared[0].Name"]);
        fields["Rows[0].Name"] = "Cover";
        fields = Parse(await Html(await Post(browser, id, fields, "down:0")));
        Assert.Equal(("Tyres", "Cover"), (fields["Rows[0].Name"], fields["Rows[1].Name"]));
        fields = Parse(await Html(await Post(browser, id, fields, "up:1")));
        Assert.Equal(("Cover", "Tyres"), (fields["Rows[0].Name"], fields["Rows[1].Name"]));
        fields["Rows[0].Price"] = "10";
        fields["Rows[1].Price"] = "300";
        fields["Rows[1].PerUnit"] = "40.000";
        fields["Shared[0].Value"] = "5.000";
        var taken = await Html(await Post(browser, id, fields, "out:1"));
        Assert.Contains("Tyres taken out", taken);
        Assert.Contains("value=\"back:1\" aria-label=\"Undo, put Tyres back\">Undo</button>", taken);
        Assert.DoesNotContain("<label class=\"shared\">", taken);
        Assert.Contains("<span data-year-total>€ 120<small>,00</small></span>", taken);

        var back = Parse(await Html(await Post(browser, id, Parse(taken), "back:1")));
        Assert.Equal(("300", "40.000", "5.000"),
            (back["Rows[1].Price"], back["Rows[1].PerUnit"], back["Shared[0].Value"]));
        Assert.Single(Line(id).Versions);

        var used = Parse(taken);
        used["From"] = "2027-01-01";
        await Post(browser, id, used, "use");

        Assert.Equal(["Cover"], Stored(id).Rows.Select(row => row.Name));
        Assert.Empty(Stored(id).Shared);
    }

    [Fact]
    public async Task The_budget_links_a_calculated_line_until_its_amount_is_typed_by_hand()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        await Use(browser, id, "Water", Water);
        var link = $"<a href=\"/budget/regel/{id}/berekening\">calculated</a>";

        var budget = await Page(browser, "/budget?open=Home&datum=2027-01-01");

        Assert.Contains(link, budget);
        Assert.Contains($"href=\"/budget/regel/{id}/berekening\">Open the calculation</a>", budget);
        Assert.DoesNotContain("name=\"Amount\"", budget);
        Assert.Contains(link, await Page(browser, "/budget?open=Home"));

        Store.ChangeAmount(id, new AmountVersion(25, Rhythm.Monthly, new DateOnly(2027, 2, 1)), null, User);
        var typed = await Page(browser, "/budget?open=Home&datum=2027-02-01");

        Assert.DoesNotContain("calculated</a>", typed);
        Assert.Contains("name=\"Amount\"", typed);
        const string says = "no longer follows its calculation: the amount was typed by hand.";
        const string later = $"From 1 February 2027 this line {says}";
        Assert.Contains(later, await Page(browser, $"/budget/regel/{id}"));
        Assert.Contains($"{later} Use the calculation from that date to follow it again.",
            await Page(browser, Address(id)));

        _clock.Fixed = new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.Contains($"This line {says}", await Page(browser, $"/budget/regel/{id}"));
        Assert.Contains($"This line {says} Use the calculation to follow it again.", await Page(browser, Address(id)));
    }

    [Fact]
    public async Task A_calculation_used_before_a_later_typed_amount_says_from_when_the_line_stops_following_it()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        Store.ChangeAmount(id, new AmountVersion(25, Rhythm.Monthly, new DateOnly(2027, 7, 1)), null, User);

        var page = await Follow(browser, await Use(browser, id, "Water", Water));

        Assert.Contains("From 1 July 2027 this line no longer follows its calculation", page);

        var fields = await Fields(browser, Address(id));
        fields["From"] = "2027-07-01";
        var again = await Follow(browser, await Post(browser, id, fields, "use"));

        Assert.DoesNotContain("no longer follows", again);
    }

    [Fact]
    public async Task Earlier_calculations_say_what_changed_and_open_as_they_were()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        await Use(browser, id, "Water", Water);
        var fields = await Fields(browser, Address(id));
        fields["Rows[1].Price"] = "1,60";
        fields["Rows[1].Quantity"] = "120";
        fields["From"] = "2027-07-01";
        await Post(browser, id, fields, "use");

        var page = await Page(browser, Address(id));

        Assert.Matches("1 July 2027.*Water, Used: price 1,50 → 1,60.*Water, Used: usage 100 → 120 m³.*1 January 2027.*The first",
            page.ReplaceLineEndings(" "));
        var first = Regex.Matches(page, "\\?earlier=(\\d+)").Last().Groups[1].Value;
        var opened = await Page(browser, $"{Address(id)}?earlier={first}");
        Assert.Contains("You see the calculation that counted from 1 January 2027.", opened);
        Assert.Equal(("1,50", "100"), (Parse(opened)["Rows[1].Price"], Parse(opened)["Rows[1].Quantity"]));
    }

    [Fact]
    public async Task Details_of_an_unknown_type_are_kept_and_the_amount_stays()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        using (var connection = _host.Services.GetRequiredService<Database>().Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO calculation(version_id, type, version, data) " +
                "SELECT id, 'writeoff', 3, '{}' FROM amount_version";
            command.ExecuteNonQuery();
        }

        var page = await Page(browser, Address(id, "Water"));

        Assert.Contains("These details cannot be opened.", page);
        Assert.DoesNotContain("Use in the budget", page);
        Assert.Equal(10m, Line(id).On(January)!.Amount);
    }

    [Fact]
    public async Task A_calculation_of_a_line_that_changed_meanwhile_is_not_saved_and_keeps_what_was_typed()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Filled(browser, id, "Water", Water);
        Store.ChangeAmount(id, new AmountVersion(25, Rhythm.Monthly, January), null, User);

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("Sam changed this line while you were busy. Nothing is saved.", page);
        Assert.Equal("1,50", Parse(page)["Rows[1].Price"]);
        Assert.Equal(25m, Line(id).On(January)!.Amount);
    }

    [Theory]
    [InlineData("Power and gas", "2027-01-01")]
    [InlineData("Power and gas", "2028-01-01")]
    [InlineData("Water", "2027-01-01")]
    [InlineData("Car per kilometre", "2027-01-01")]
    public async Task The_script_and_the_server_give_the_same_amounts(string template, string from)
    {
        var browser = await SignedIn();
        var id = Add("Line", 10);
        var values = template switch { "Water" => Water, "Car per kilometre" => Car, _ => PowerAndGas };
        var fields = await Filled(browser, id, template, values,
            template == "Car per kilometre" ? [(Kilometres, "5.000")] : []);
        fields["From"] = from;

        var server = await Html(await Post(browser, id, fields, "calculate"));
        var script = Script(fields);
        fields["Rows[0].Price"] = "1.234,56789";
        fields["Rows[1].Price"] = "";
        var typedServer = await Html(await Post(browser, id, fields, "calculate"));
        var typedScript = Script(await Filled(browser, id, template, values,
            template == "Car per kilometre" ? [(Kilometres, "5.000")] : []), from, (0, "1.234,56789"), (1, ""));

        Same(Shown(server), script.Opened);
        Same(Shown(typedServer), typedScript.Typed);
        Assert.Equal(Regex.IsMatch(typedServer, "data-incomplete>"), typedScript.Incomplete.Length > 0);
        Assert.True(typedScript is { CalculateHidden: true, Unsaved: true });
    }

    [Theory]
    [InlineData("", "PerMonth", "", "", "New row: enter a name.")]
    [InlineData("Heating", "Nonsense", "", "", "New row: choose what kind of row it is.")]
    [InlineData("Heating", "Usage", "Gas", "", "New row: enter the unit, such as m³ or kWh.")]
    [InlineData("long", "PerMonth", "", "", "New row: use at most 100 characters.")]
    [InlineData("Heating", "PerMonth", "long", "", "New row: use at most 100 characters.")]
    [InlineData("Heating", "Usage", "", "long", "New row: use at most 100 characters.")]
    public async Task A_row_that_cannot_be_added_says_why_and_keeps_what_was_typed(
        string name, string kind, string block, string unit, string message)
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Filled(browser, id, "Water", Water);
        var typed = new Dictionary<string, string>
        {
            ["New.Name"] = Typed(name), ["New.Block"] = Typed(block), ["New.Unit"] = Typed(unit),
        };
        foreach (var (field, value) in typed)
            fields[field] = value;
        fields["New.Kind"] = kind;

        var page = await Html(await Post(browser, id, fields, "add"));

        Assert.Contains($"<p>{message}</p>", page);
        Assert.Contains("<details class=\"addrow\" open", page);
        var after = Parse(page);
        Assert.False(after.ContainsKey($"Rows[{Water.Length}].Name"));
        Assert.All(typed, pair => Assert.Equal(pair.Value, after[pair.Key]));
        if (kind != "Nonsense")
            Assert.Contains($"<option value=\"{kind}\" selected", page);

        static string Typed(string value) => value == "long" ? new string('x', 101) : value;
    }

    [Fact]
    public async Task A_calculation_with_the_most_rows_takes_no_other_row()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Fields(browser, Address(id, "Own rows"));
        for (var index = 0; index < CalculationModel.MostRows; index++)
        {
            fields[$"Rows[{index}].Block"] = "Costs";
            fields[$"Rows[{index}].Name"] = $"Row {index}";
            fields[$"Rows[{index}].Kind"] = "PerMonth";
        }
        fields["New.Name"] = "One more";
        fields["New.Kind"] = "PerMonth";

        var page = await Html(await Post(browser, id, fields, "add"));

        Assert.Contains($"<p>A calculation has at most {CalculationModel.MostRows} rows.</p>", page);
        var after = Parse(page);
        Assert.False(after.ContainsKey($"Rows[{CalculationModel.MostRows}].Name"));
        Assert.Equal("One more", after["New.Name"]);
    }

    [Fact]
    public async Task A_row_typed_but_not_added_stays_in_view_after_Calculate()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        var fields = await Filled(browser, id, "Water", Water);
        fields["New.Name"] = "Meter";

        var page = await Html(await Post(browser, id, fields, "calculate"));

        Assert.Contains("<details class=\"addrow\" open", page);
        Assert.Equal("Meter", Parse(page)["New.Name"]);
    }

    [Theory]
    [InlineData("", "Kilometres a year is missing.")]
    [InlineData("abc", "Kilometres a year: this is not a number.")]
    [InlineData("-5", "Kilometres a year: this is not a number.")]
    public async Task A_car_without_good_kilometres_cannot_be_used(string kilometres, string message)
    {
        var browser = await SignedIn();
        var id = Add("Car", 10);

        var page = await Html(await Use(browser, id, "Car per kilometre", Car, (Kilometres, kilometres)));

        Assert.Contains("Nothing is saved.", page);
        Assert.Contains($"<p>{message}</p>", page);
        Assert.Equal(kilometres, Parse(page)["Shared[0].Value"]);
        Assert.Single(Line(id).Versions);
        Assert.Null(Store.LastCalculationOf(id));
    }

    [Theory]
    [InlineData("2027-03-01")]
    [InlineData("2027-04-01")]
    public async Task A_calculation_cannot_count_from_the_day_the_line_stops_or_later(string from)
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);
        var fields = await Filled(browser, id, "Water", Water);
        fields["From"] = from;

        var page = await Html(await Post(browser, id, fields, "use"));

        Assert.Contains("The line stops on 1 March 2027. A new amount must start earlier.", page);
        Assert.Single(Line(id).Versions);
        Assert.Null(Store.LastCalculationOf(id));
    }

    [Fact]
    public async Task An_old_budget_tab_says_what_is_wrong_with_an_amount_for_a_line_that_got_a_calculation()
    {
        var browser = await SignedIn();
        var id = Add("Water", 10);
        await Use(browser, id, "Water", Water);

        var page = await Html(await TemporaryHost.Submit(browser, "/budget", "/budget",
            ("Line", $"{id}"), ("Seen", $"{Store.Changes().Max(change => change.Id)}"), ("Amount", "abc"), ("Every", "1"), ("Unit", "months"), ("From", "2027-02-01")));

        Assert.Contains("<p>This is not an amount. Type for example 1.234,50.</p>", page);
    }

    private static void Same(Amounts server, Amounts script)
    {
        Assert.Equal(server.Results, script.Results);
        Assert.Equal(server.Subtotals, script.Subtotals);
        Assert.Equal((server.Year, server.Month), (script.Year, script.Month));
    }

    private static Amounts Shown(string page)
    {
        string Text(Match match) => Regex.Replace(match.Groups[1].Value, "<[^>]*>", "").Trim();
        string One(string name) => Text(Regex.Match(page, $"<span data-{name}-total>(.*?)</span> per "));
        return new Amounts(
            Regex.Matches(page, "<span class=\"n\" data-result>((?:<span[^>]*>.*?</span>|.)*?)</span>", RegexOptions.Singleline)
                .Select(Text).ToList(),
            Regex.Matches(page, "<span class=\"n\" data-sub=\"[^\"]*\">(.*?)</span></div>").Select(Text).ToList(),
            One("year"), One("month"));
    }

    private static Scripted Script(Dictionary<string, string> fields, string? from = null, params (int, string)[] typed)
    {
        var rows = Enumerable.Range(0, fields.Keys.Count(key => key.EndsWith("].Kind", StringComparison.Ordinal)))
            .Select(index =>
            {
                string? Field(string name) => fields.GetValueOrDefault($"Rows[{index}].{name}");
                return new
                {
                    Kind = Field("Kind"), Block = Field("Block"), Unit = Field("Unit"), Shared = Field("Shared") ?? "",
                    Price = Field("Price") ?? "", Quantity = Field("Quantity") ?? "", Per = Field("PerUnit") ?? "",
                };
            })
            .ToList();
        var shared = fields.Keys.Where(key => Regex.IsMatch(key, "^Shared\\[\\d+\\]\\.Name$"))
            .ToDictionary(key => fields[key], key => fields[key.Replace("Name", "Value")]);
        var start = new ProcessStartInfo("node")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "calc-page.js"), Path.Combine(AppContext.BaseDirectory, "calc.js") },
        };
        using var node = Process.Start(start)!;
        node.StandardInput.Write(JsonSerializer.Serialize(
            new { From = from ?? fields["From"], rows, shared, Typed = typed.Select(pair => new object[] { pair.Item1, pair.Item2 }) }, Json));
        node.StandardInput.Close();
        var error = node.StandardError.ReadToEndAsync();
        var output = node.StandardOutput.ReadToEnd();
        node.WaitForExit();
        Assert.True(node.ExitCode == 0, error.Result);
        return JsonSerializer.Deserialize<Scripted>(output, Json)!;
    }

    private static Dictionary<string, string> Parse(string page) => Regex.Matches(page, "<input [^>]*>")
        .Select(match => (
            Name: Regex.Match(match.Value, " name=\"([^\"]+)\""),
            Value: Regex.Match(match.Value, " value=\"([^\"]*)\"")))
        .Where(input => input.Name.Success && input.Name.Groups[1].Value != "__RequestVerificationToken")
        .ToDictionary(input => input.Name.Groups[1].Value, input => input.Value.Groups[1].Value);

    private static async Task<Dictionary<string, string>> Fields(HttpClient browser, string address) =>
        Parse(await Page(browser, address));

    private static async Task<Dictionary<string, string>> Filled(HttpClient browser, long id, string template,
        (string Price, string Quantity, string PerUnit)[] rows, params (string Name, string Value)[] shared)
    {
        var fields = await Fields(browser, Address(id, template));
        for (var index = 0; index < rows.Length; index++)
        {
            fields[$"Rows[{index}].Price"] = rows[index].Price;
            if (fields.ContainsKey($"Rows[{index}].Quantity"))
                fields[$"Rows[{index}].Quantity"] = rows[index].Quantity;
            if (fields.ContainsKey($"Rows[{index}].PerUnit"))
                fields[$"Rows[{index}].PerUnit"] = rows[index].PerUnit;
        }

        for (var index = 0; index < shared.Length; index++)
            fields[$"Shared[{index}].Value"] = shared[index].Value;

        return fields;
    }

    private static async Task<HttpResponseMessage> Use(HttpClient browser, long id, string template,
        (string Price, string Quantity, string PerUnit)[] rows, params (string Name, string Value)[] shared) =>
        await Post(browser, id, await Filled(browser, id, template, rows, shared), "use");

    private static async Task<Dictionary<string, string>> Added(
        HttpClient browser, long id, Dictionary<string, string> fields, string name, string kind)
    {
        var sent = new Dictionary<string, string>(fields) { ["New.Name"] = name, ["New.Kind"] = kind };
        return Parse(await Html(await Post(browser, id, sent, "add")));
    }

    private static Task<HttpResponseMessage> Post(HttpClient browser, long id, Dictionary<string, string> fields, string what) =>
        TemporaryHost.Submit(browser, Address(id), Address(id),
            [.. fields.Where(field => field.Key != "Do").Select(field => (field.Key, field.Value)), ("Do", what)]);

    private static string Address(long id, string? template = null) =>
        $"/budget/regel/{id}/berekening" + (template is null ? "" : $"?template={Uri.EscapeDataString(template)}");

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Page(browser, response.Headers.Location!.ToString());
    }

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private static string Message(string page)
    {
        var saved = Regex.Match(page, "<section class=\"saved[^\"]*\" role=\"status\">(.*?)</section>", RegexOptions.Singleline);
        var text = Regex.Replace(saved.Groups[1].Value, "<input[^>]*>|</?small>|</?s>|</?strong>", "");
        return Regex.Replace(Regex.Replace(text, "<[^>]*>", " "), "\\s+", " ").Trim();
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private Calculation Stored(long id) => Assert.IsType<Calculation>(Store.LastCalculationOf(id));

    private BudgetLine Line(long id) => Store.Lines().Single(line => line.Id == id);

    private long Add(string name, decimal amount, DateOnly? from = null) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Home", name, null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, from)), User);

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _host.Services.GetRequiredService<Users>().Rename(User, "Sam");
        _clock.Fixed = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        return browser;
    }

    private sealed record Amounts(List<string> Results, List<string> Subtotals, string Year, string Month);

    private sealed record Scripted(Amounts Opened, Amounts Typed, bool CalculateHidden, bool Unsaved, string Incomplete);

    private sealed class Clock : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public DateTimeOffset? Fixed { get; set; }

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }
}
