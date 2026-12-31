using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class MetersPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Page = "/budget/meters";

    private static readonly DateOnly Today = new(2027, 12, 31);

    private readonly TemporaryHost _host = new();

    public MetersPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = new FakeTimeProvider(new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero));
    }

    public void Dispose() => _host.Dispose();

    private MeterStore Store => _host.Services.GetRequiredService<MeterStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task A_reading_is_typed_in_one_line_with_today_as_its_date()
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");

        var form = await Read(browser, Page);
        var saved = await Follow(browser, await Type(browser, gas, "1.234"));

        Assert.Contains("name=\"Date\" value=\"2027-12-31\"", form);
        Assert.Contains("Saved: Gas, 1.234 m³ on 31 December 2027.", saved);
        Assert.Equal(new Reading(gas, Today, 1234), Assert.Single(Store.Readings()[gas]));
    }

    [Fact]
    public async Task A_lower_reading_asks_new_meter_or_a_mistake_and_saves_only_after_the_answer()
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");
        Store.AddReadings([new Reading(gas, Today.AddDays(-10), 5000)], User);

        var asked = await Text(await Type(browser, gas, "12"));

        Assert.Contains("New meter, or a mistake?", asked);
        Assert.Single(Store.Readings()[gas]);

        await Type(browser, gas, "12", answer: "new");

        Assert.True(Store.Readings()[gas].Last().NewMeter);
    }

    [Theory]
    [InlineData("", "2027-12-31", "Type the number on the meter.")]
    [InlineData("abc", "2027-12-31", "This is not a reading.")]
    [InlineData("-1", "2027-12-31", "This is not a reading.")]
    [InlineData("10", "2028-01-01", "The date of a reading cannot be after today.")]
    [InlineData("10", "soon", "Enter a valid date.")]
    [InlineData("900", "2027-01-01", "The reading of 1 June 2027 is lower: 500.")]
    public async Task A_wrong_reading_says_what_is_wrong_and_saves_nothing(string value, string date, string message)
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");
        Store.AddReadings([new Reading(gas, new DateOnly(2027, 6, 1), 500)], User);

        var page = await Text(await Type(browser, gas, value, date));

        Assert.Contains("Nothing is saved.", page);
        Assert.Contains(message, page);
        Assert.Single(Store.Readings()[gas]);
    }

    [Fact]
    public async Task A_meter_needs_a_new_name_and_a_unit()
    {
        var browser = await SignedIn();

        await Add(browser, "Gas", "m3");
        var twice = await Text(await Add(browser, "gas", "m³"));
        var empty = await Text(await Add(browser, "", ""));

        Assert.Equal(("Gas", "m³"), (Assert.Single(Store.All()).Name, Store.All()[0].Unit));
        Assert.Contains("There is already a meter gas.", twice);
        Assert.Contains("Give the meter a name.", empty);
        Assert.Contains("Enter the unit", empty);
    }

    [Fact]
    public async Task The_same_file_twice_changes_nothing()
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");
        const string file = "date;meter;reading\n2027-01-01;Gas;1.000\n2027-02-01;gas;1.100\n";

        var first = await Follow(browser, await Import(browser, file));
        var second = await Follow(browser, await Import(browser, file));

        Assert.Contains("Imported: 2 readings added, 0 already there.", first);
        Assert.Contains("Imported: 0 readings added, 2 already there.", second);
        Assert.Equal(2, Store.Readings()[gas].Count());
    }

    [Theory]
    [InlineData("date;meter;reading\n2027-01-01;Gas;10\n2027-02-01;Oil;5\n", "Line 3: there is no meter “Oil”.")]
    [InlineData("date;meter;reading\n2027-01-01;Gas;10\n2027-02-01;Gas;5\n", "Line 3: Gas goes down on 1 February 2027.")]
    [InlineData("date;meter;reading\n2027-01-01;Gas;10\nsoon;Gas;50\n", "Line 3: 'soon' is not a date.")]
    public async Task A_file_with_a_wrong_line_saves_nothing_and_names_the_line(string file, string message)
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");

        var page = await Text(await Import(browser, file));

        Assert.Contains(message, page);
        Assert.Empty(Store.Readings()[gas]);
    }

    [Fact]
    public async Task A_usage_row_is_connected_to_a_meter_or_to_the_difference_of_two()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var used = Store.Add("Gas", "m³");
        var back = Store.Add("Gas back", "m³");

        await Connect(browser, line, used.ToString(), back.ToString());
        Assert.Equal(new MeterLink(line, "Gas", "Used", used, back), Assert.Single(Store.Links()));

        var same = await Text(await Connect(browser, line, used.ToString(), used.ToString()));
        Assert.Contains("choose two different meters", same);

        await Connect(browser, line, "", "");
        Assert.Empty(Store.Links());
    }

    [Fact]
    public async Task An_expectation_fills_the_row_and_changes_nothing_before_Use_in_the_budget()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var gas = Connected(line, (Today.AddYears(-1), 1000), (Today, 2250));

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));
        var filled = await Text(await Fill(browser, line, "1.100", "1,20"));

        Assert.Contains("last 12 months: 1.250 m³", page);
        Assert.Contains("value=\"fill:0\">At this rate it will be 1.250 m³: € 15,00 more per month</button>", page);
        Assert.Contains($"href=\"/budget/meters#meter-{gas}\"", page);
        Assert.DoesNotContain("The season", page);
        Assert.Contains("value=\"1.250\"", filled);
        Assert.DoesNotContain("At this rate", filled);
        Assert.Equal(110m, Budget.Lines().Single().On(Today.AddDays(1))!.Amount);
        Assert.Equal(1100m, ((Calculation)Budget.LastCalculationOf(line)!).Rows[0].Quantity);
    }

    [Fact]
    public async Task An_expectation_keeps_what_was_changed_and_not_yet_saved()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        Connected(line, (Today.AddYears(-1), 1000), (Today, 2250));

        var filled = await Text(await Fill(browser, line, "1.100", "1,50"));

        Assert.Contains("value=\"1,50\"", filled);
        Assert.Contains("value=\"1.250\"", filled);
        Assert.Equal(1.20m, ((Calculation)Budget.LastCalculationOf(line)!).Rows[0].Price);
    }

    [Fact]
    public async Task The_cost_of_a_year_of_a_linked_meter_follows_its_usage_and_names_the_whole_line()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var used = Connected(line, (Today.AddYears(-1), 1000), (Today, 2250));
        var other = Store.Add("Gas in the shed", "m³");

        var page = await Read(browser, Page);

        Assert.Equal("€ 1.500,00 for all of Power and gas", Cost(page, used));
        Assert.Equal("", Cost(page, other));
    }

    [Fact]
    public async Task The_cost_of_a_year_takes_the_usage_less_that_of_the_second_meter()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var used = Connected(line, (Today.AddYears(-1), 1000), (Today, 3000));
        var back = Store.Add("Gas back", "m³");
        Store.AddReadings([new Reading(back, Today.AddYears(-1), 100), new Reading(back, Today, 600)], User);
        Store.Connect(line, "Gas", "Used", used, back);

        var page = await Read(browser, Page);

        Assert.Equal("€ 1.800,00 for all of Power and gas", Cost(page, used));
        Assert.Equal("", Cost(page, back));
    }

    [Fact]
    public async Task A_meter_with_too_few_readings_shows_no_cost_of_a_year()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var gas = Connected(line, (Today.AddDays(-30), 0), (Today, 90));

        var page = await Read(browser, Page);

        Assert.Equal("", Cost(page, gas));
    }

    private static string Cost(string page, long meter)
    {
        var row = Regex.Match(WebUtility.HtmlDecode(page),
            $"id=\"meter-{meter}\">\\s*<summary>.*?<span class=\"n\">(.*?)</span></summary>", RegexOptions.Singleline);
        Assert.True(row.Success);
        return Regex.Replace(Regex.Replace(row.Groups[1].Value, "<small class=\"under\">", " "), "<[^>]+>", "").Trim();
    }

    [Fact]
    public async Task With_readings_that_stopped_long_ago_the_row_names_the_last_date()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        Connected(line, (new DateOnly(2027, 1, 1), 0), (new DateOnly(2027, 4, 1), 90));

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));

        Assert.Contains("1 January 2027 to 1 April 2027: 90 m³", page);
        Assert.DoesNotContain("since 1 January", page);
    }

    [Fact]
    public async Task A_history_with_a_replaced_meter_imports_after_the_new_meter_is_typed()
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");
        const string file = "date;meter;reading\n2027-01-01;Gas;5.000\n2027-02-01;Gas;12\n2027-03-01;Gas;40\n";

        var refused = await Text(await Import(browser, file));
        await Type(browser, gas, "12", "2027-02-01", answer: "new");
        var imported = await Follow(browser, await Import(browser, file));

        Assert.Contains("answer “New meter”", refused);
        Assert.Contains("Imported: 2 readings added, 1 already there.", imported);
        Assert.True(Store.Readings()[gas].Single(reading => reading.Value == 12).NewMeter);
    }

    [Fact]
    public async Task A_wrong_row_keeps_the_choices_of_all_rows()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var used = Store.Add("Gas", "m³");

        var page = await Text(await Connect(browser, line, used.ToString(), used.ToString()));

        Assert.Equal(2, Regex.Matches(page, $"<option value=\"{used}\" selected=\"selected\">Gas</option>").Count);
        Assert.Empty(Store.Links());
    }

    [Fact]
    public async Task With_less_than_a_year_of_gas_the_season_makes_the_expectation_uncertain()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        Connected(line, (Today.AddDays(-100), 0), (Today, 500));

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));

        Assert.Contains("since 22 September 2027: 500 m³", page);
        Assert.Contains("At this rate it will be 1.825 m³", page);
        Assert.Contains("The season makes this uncertain.", page);
    }

    [Fact]
    public async Task With_30_days_of_readings_the_row_shows_the_usage_and_no_expectation()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        Connected(line, (Today.AddDays(-30), 0), (Today, 90));

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));

        Assert.Contains("since 1 December 2027: 90 m³", page);
        Assert.DoesNotContain("At this rate", page);
    }

    [Fact]
    public async Task A_row_of_one_meter_less_another_shows_the_difference_and_its_expectation()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var used = Connected(line, (Today.AddYears(-1), 1000), (Today, 3000));
        var back = Store.Add("Gas back", "m³");
        Store.AddReadings([new Reading(back, Today.AddYears(-1), 100), new Reading(back, Today, 600)], User);
        Store.Connect(line, "Gas", "Used", used, back);

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));

        Assert.Contains("last 12 months: 1.500 m³", page);
        Assert.Contains("At this rate it will be 1.500 m³: € 40,00 more per month", page);
    }

    [Fact]
    public async Task With_one_reading_of_the_second_meter_the_row_says_that_both_need_more()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var used = Connected(line, (Today.AddYears(-1), 1000), (Today, 3000));
        var back = Store.Add("Gas back", "m³");
        Store.AddReadings([new Reading(back, Today, 600)], User);
        Store.Connect(line, "Gas", "Used", used, back);

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));

        Assert.Contains("not enough readings of both meters yet", page);
        Assert.DoesNotContain("At this rate", page);
    }

    [Fact]
    public async Task A_meter_with_another_unit_is_not_offered_and_not_connected_to_a_row()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        Store.Add("Gas", "m³");
        var power = Store.Add("Power", "kWh");

        var page = await Read(browser, Page);
        var response = await Connect(browser, line, power.ToString(), "");

        Assert.DoesNotContain($"<option value=\"{power}\">Power</option>", page);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(Store.Links());
    }

    [Fact]
    public async Task A_connected_meter_with_another_unit_than_the_row_shows_no_usage()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        var power = Store.Add("Power", "kWh");
        Store.AddReadings([new Reading(power, Today.AddYears(-1), 0), new Reading(power, Today, 2000)], User);
        Store.Connect(line, "Gas", "Used", power, null);

        var page = WebUtility.HtmlDecode(await Read(browser, Calculation(line)));

        Assert.DoesNotContain("last 12 months", page);
        Assert.DoesNotContain("At this rate", page);
    }

    [Fact]
    public async Task Two_rows_with_one_name_and_other_units_are_one_row_to_connect()
    {
        var browser = await SignedIn();
        var line = Energy(1100);
        Budget.UseCalculation(line,
            new Calculation(
                [
                    new CalcRow("Gas", "Used", null, CalcKind.Usage, 1.20m, 1100, "m³", null, null),
                    new CalcRow("Gas", "Used", null, CalcKind.Usage, 0.40m, 100, "kWh", null, null),
                ],
                new Dictionary<string, decimal>()),
            Rhythm.Monthly, new DateOnly(2027, 2, 1), User);
        var gas = Store.Add("Gas", "m³");

        var page = await Read(browser, Page);
        await Follow(browser, await Connect(browser, line, gas.ToString(), ""));

        Assert.Single(Regex.Matches(page, "name=\"rows\\[\\d+\\]\\.Row\""));
        Assert.Equal(gas, Assert.Single(Store.Links()).MeterId);
    }

    [Fact]
    public async Task A_removed_reading_no_longer_counts_stays_away_after_an_import_and_Undo_puts_it_back()
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");
        Store.AddReadings([new Reading(gas, new DateOnly(2027, 3, 3), 12000)], User);
        var id = Store.Entered().Single().Id;

        var removed = await Remove(browser, id);
        var told = await Follow(browser, removed);

        Assert.Contains("Removed: Gas, 12.000 m³ on 3 March 2027.", told);
        Assert.Empty(Store.Readings()[gas]);

        var imported = await Follow(browser, await Import(browser, "date;meter;reading\n2027-03-03;Gas;12.000\n"));
        Assert.Contains("0 readings added, 0 already there. 1 reading removed before, not added again.", imported);

        var key = Regex.Match(told, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        var undone = await Follow(browser,
            await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Undo", ("key", key)));

        Assert.Contains("Undone: Gas, 12.000 m³ on 3 March 2027 is back.", undone);
        Assert.Single(Store.Readings()[gas]);
    }

    [Fact]
    public async Task A_reading_that_keeps_a_later_one_from_being_lower_stays()
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");
        Store.AddReadings(
            [
                new Reading(gas, new DateOnly(2027, 1, 1), 5000),
                new Reading(gas, new DateOnly(2027, 2, 1), 12, true),
                new Reading(gas, new DateOnly(2027, 3, 1), 40),
            ], User);

        var page = await Text(await Remove(browser, Store.Entered()[1].Id));

        Assert.Contains("Without this reading, the one of 1 March 2027 is lower: 40.", page);
        Assert.Equal(3, Store.Readings()[gas].Count());
    }

    [Theory]
    [InlineData(null, "Choose a file first.")]
    [InlineData(1024 * 1024 + 1, "This file is larger than 1 MB, so nothing is saved.")]
    public async Task A_missing_or_too_large_file_saves_nothing(int? size, string message)
    {
        var browser = await SignedIn();
        var gas = Store.Add("Gas", "m³");

        var page = await Text(await Import(browser, size is { } length ? new string('x', length) : null));

        Assert.Contains(message, page);
        Assert.Empty(Store.Readings()[gas]);
    }

    private Task<HttpResponseMessage> Remove(HttpClient browser, long id) =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler=Remove", ("id", id.ToString()));

    private long Connected(long line, params (DateOnly Date, decimal Value)[] readings)
    {
        var gas = Store.Add("Gas", "m³");
        Store.AddReadings(readings.Select(reading => new Reading(gas, reading.Date, reading.Value)), User);
        Store.Connect(line, "Gas", "Used", gas, null);
        return gas;
    }

    private long Energy(decimal quantity)
    {
        var id = Budget.AddLine(new NewLine("joint", "Energy", "Power and gas", null, LineKind.Bill,
            new AmountVersion(100, Rhythm.Monthly, null), false), User);
        Budget.UseCalculation(id,
            new Calculation([new CalcRow("Gas", "Used", null, CalcKind.Usage, 1.20m, quantity, "m³", null, null)],
                new Dictionary<string, decimal>()),
            Rhythm.Monthly, new DateOnly(2027, 1, 1), User);
        return id;
    }

    private static string Calculation(long line) => $"/budget/regel/{line}/berekening";

    private Task<HttpResponseMessage> Fill(HttpClient browser, long line, string quantity, string price) =>
        TemporaryHost.Submit(browser, Calculation(line), Calculation(line), ("From", "2028-01-01"), ("Do", "fill:0"),
            ("Rows[0].Block", "Gas"), ("Rows[0].Name", "Used"), ("Rows[0].Kind", "Usage"), ("Rows[0].Unit", "m³"),
            ("Rows[0].Quantity", quantity), ("Rows[0].Price", price));

    private Task<HttpResponseMessage> Type(HttpClient browser, long meter, string value, string date = "2027-12-31",
        string answer = "") =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler=Reading",
            ("Meter", meter.ToString()), ("Value", value), ("Date", date), ("Answer", answer));

    private static Task<HttpResponseMessage> Add(HttpClient browser, string name, string unit) =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler=Add", ("name", name), ("unit", unit));

    private static Task<HttpResponseMessage> Connect(HttpClient browser, long line, string meter, string minus) =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler=Connect", ("rows[0].Line", line.ToString()),
            ("rows[0].Block", "Gas"), ("rows[0].Row", "Used"), ("rows[0].Meter", meter), ("rows[0].Minus", minus));

    private static async Task<HttpResponseMessage> Import(HttpClient browser, string? file)
    {
        var html = await browser.GetStringAsync(Page);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        if (file is not null)
            form.Add(new StringContent(file), "file", "meters.csv");

        return await browser.PostAsync($"{Page}?handler=Import", form);
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    private static Task<string> Read(HttpClient browser, string address) => browser.GetStringAsync(address);

    private static async Task<string> Text(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return WebUtility.HtmlDecode(await browser.GetStringAsync(response.Headers.Location));
    }
}
