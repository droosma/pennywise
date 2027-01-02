using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Excel;

namespace Pennywise.Host.Tests;

public sealed class StartPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public StartPageTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_totals_on_the_check_page_are_the_totals_of_the_budget_after_saving()
    {
        var browser = await SignedIn();

        var check = await Check(browser, Sample());

        Assert.Contains("11 lines and 2 incomes read, no errors.", check);
        Assert.Contains("Nothing is saved until you press the button.", check);
        Assert.Contains("<span class=\"state\">Not saved yet</span>", check);
        Assert.Contains("<strong><bdi>start.xlsx</bdi></strong>", check);
        Assert.Contains("Save as my budget</button>", check);
        Assert.Matches("<form class=\"savebar\"[^>]*>(?s).*</form>\\s*</div>\\s*<nav class=\"menubar\"", check);
        Assert.DoesNotContain("<details open", check);
        Assert.Empty(Store.Lines());

        var saved = await Save(browser, Payload(check));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var after = await Page(browser, saved.Headers.Location!.OriginalString);
        Assert.StartsWith("/budget?melding=", saved.Headers.Location.OriginalString);
        Assert.Contains("Saved: 11 lines and 2 incomes", after);
        Assert.Equal(11, Store.Lines().Count);
        Assert.All(Store.Lines(), line => Assert.Null(Assert.Single(line.Versions).From));
        Assert.Equal(2, Store.Incomes().Count);
        Assert.All(Store.Changes(), change => Assert.Equal(User, change.UserId));
        foreach (var owner in new[] { "joint", "Kim", "Robin" })
        {
            var budget = await Page(browser, $"/budget?van={owner}");
            var total = Totals(budget).Last();
            Assert.Contains(total, Totals(check));
        }

        Assert.Equal(3, Totals(check).Count);
    }

    [Fact]
    public async Task Only_a_saved_line_links_to_its_form()
    {
        var browser = await SignedIn();

        var check = await Check(browser, Sample());
        await Save(browser, Payload(check));
        var budget = await Page(browser, "/budget");

        Assert.DoesNotContain("href=\"/budget/regel/", check);
        Assert.Contains($"href=\"/budget/regel/{Store.Lines().First(line => line.Owner == "joint").Id}\"", budget);
    }

    [Fact]
    public async Task Rows_that_do_not_add_up_get_one_line_on_the_check_page_for_all_owners_together()
    {
        var browser = await SignedIn();

        var check = await Check(browser, SheetWithRows(
            ["Gezamenlijk", "Home", "Power", "", "Rekening", 100, "", "jaar"],
            ["Gezamenlijk", "Home", "Water", "", "Rekening", 100, "", "jaar"],
            ["Gezamenlijk", "Home", "Gas", "", "Rekening", 100, "", "jaar"],
            ["Kim", "Home", "Power", "", "Rekening", 100, "", "jaar"],
            ["Kim", "Home", "Water", "", "Rekening", 100, "", "jaar"],
            ["Kim", "Home", "Gas", "", "Rekening", 100, "", "jaar"]));

        Assert.Single(Regex.Matches(check, "Rows are rounded to the cent, the total is exact\\."));
        Assert.DoesNotContain("Rounding difference", check);
    }

    [Fact]
    public async Task A_sheet_with_one_wrong_row_saves_nothing_and_names_the_row()
    {
        var browser = await SignedIn();

        var page = await Check(browser, SampleWith("E6", "Gokje"));

        Assert.Contains("Nothing is saved", page);
        Assert.Contains("Sheet “Budget”, row 6: Unknown “Soort” value “Gokje”.", page);
        Assert.Contains("The totals are without the rows with an error.", page);
        Assert.DoesNotContain("name=\"rijen\"", page);
        Assert.Empty(Store.Lines());
        Assert.Empty(Store.Incomes());
    }

    [Fact]
    public async Task A_budget_that_is_not_empty_refuses_the_import()
    {
        var browser = await SignedIn();
        var payload = Payload(await Check(browser, Sample()));
        var token = await Token(browser);
        Store.AddLine(new NewLine("joint", "Wonen", "Water", null, LineKind.Bill,
            new AmountVersion(20, Rhythm.Monthly, null)), User);

        var page = await Page(browser, "/budget/start");
        var saved = await browser.PostAsync("/budget/start?handler=Opslaan", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["rijen"] = payload, ["__RequestVerificationToken"] = token }));
        var checkedAgain = await Upload(browser, token, Sample());

        Assert.Contains("There is already a budget", page);
        Assert.DoesNotContain("action=\"/budget", page);
        Assert.Contains("There is already a budget", WebUtility.HtmlDecode(await saved.Content.ReadAsStringAsync()));
        Assert.Contains("There is already a budget", WebUtility.HtmlDecode(await checkedAgain.Content.ReadAsStringAsync()));
        Assert.Single(Store.Lines());
        Assert.Empty(Store.Incomes());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public async Task Each_owner_on_the_check_page_has_a_tab_that_shows_their_lines(int owners)
    {
        var browser = await SignedIn();

        var check = await Check(browser, SheetWithOwners(owners));
        var styles = await browser.GetStringAsync("/app.css");

        var tabs = Regex.Matches(check,
            "<input type=\"radio\" name=\"whose\" id=\"whose-(\\d+)\"( checked=\"checked\")?\\s*/?>\\s*" +
            "<label for=\"whose-\\1\">([^<]*)</label>\\s*<section aria-label=\"\\3\">");
        Assert.Equal(Names(owners), tabs.Select(tab => tab.Groups[3].Value));
        Assert.Equal(Enumerable.Range(0, owners).Select(index => $"{index}"), tabs.Select(tab => tab.Groups[1].Value));
        Assert.Equal("0", Assert.Single(tabs, tab => tab.Groups[2].Success).Groups[1].Value);
        Assert.Equal(owners, Regex.Count(check, "<section aria-label="));
        Assert.Contains("<div class=\"switch\">", check);
        Assert.All(Enumerable.Range(1, owners), number => Assert.Contains(
            $".switch > input:nth-of-type({number}):checked ~ section:nth-of-type({number})", styles));
    }

    [Fact]
    public async Task With_more_than_eight_owners_the_check_page_shows_each_one_under_a_heading()
    {
        var browser = await SignedIn();

        var check = await Check(browser, SheetWithOwners(9));

        Assert.DoesNotContain("name=\"whose\"", check);
        Assert.DoesNotContain("class=\"switch\"", check);
        Assert.Equal(Names(9), Regex.Matches(check, "<section aria-label=\"([^\"]*)\">\\s*<h2>\\1</h2>")
            .Select(section => section.Groups[1].Value));
    }

    [Theory]
    [InlineData(10, "cannot be read as an Excel file")]
    [InlineData(5 * 1024 * 1024 + 1, "The file is larger than 5 MB.")]
    public async Task A_file_that_cannot_be_used_gives_a_message(int size, string message)
    {
        var browser = await SignedIn();

        var page = await Check(browser, new byte[size]);

        Assert.Contains(message, page);
        Assert.DoesNotContain("This is what Pennywise read", page);
        Assert.Empty(Store.Lines());
    }

    [Fact]
    public async Task A_request_far_over_the_limit_is_sent_back_with_the_message()
    {
        var browser = await SignedIn();

        var response = await Upload(browser, await Token(browser), new byte[6 * 1024 * 1024]);

        Assert.Equal("/budget/start?fout=groot", response.Headers.Location!.OriginalString);
        Assert.Contains("The file is larger than 5 MB.", await Page(browser, "/budget/start?fout=groot"));
    }

    [Fact]
    public async Task A_changed_check_result_is_not_saved()
    {
        var browser = await SignedIn();

        var response = await Save(browser, "veranderd");

        Assert.Contains("The check has expired, so nothing is saved.", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Empty(Store.Lines());
    }

    [Fact]
    public async Task No_file_asks_for_one_and_the_empty_sheet_downloads()
    {
        var browser = await SignedIn();
        var content = new MultipartFormDataContent { { new StringContent(await Token(browser)), "__RequestVerificationToken" } };

        var response = await browser.PostAsync("/budget/start?handler=Controleren", content);
        var download = await browser.GetAsync("/budget/start?handler=Leeg");

        Assert.Contains("Choose a file first.", await response.Content.ReadAsStringAsync());
        Assert.Equal("start-sheet.xlsx", download.Content.Headers.ContentDisposition!.FileName);
        using var workbook = new XLWorkbook(new MemoryStream(await download.Content.ReadAsByteArrayAsync()));
        Assert.Equal(["Budget", "Inkomen"], workbook.Worksheets.Select(sheet => sheet.Name));
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private static byte[] Sample() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "samples", "start.xlsx"));

    private static byte[] SampleWith(string cell, string value)
    {
        using var workbook = new XLWorkbook(new MemoryStream(Sample()));
        workbook.Worksheet("Budget").Cell(cell).Value = value;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static IEnumerable<string> Names(int owners) =>
        Enumerable.Range(1, owners - 1).Select(number => $"Person {number}").Prepend("Joint");

    private static byte[] SheetWithOwners(int owners) => SheetWithRows(Enumerable.Range(0, owners)
        .Select(index => new object[] { index == 0 ? "Gezamenlijk" : $"Person {index}", "Home", "Power", "", "Rekening", 10, "", "maand" })
        .ToArray());

    private static byte[] SheetWithRows(params object[][] rows)
    {
        using var workbook = new XLWorkbook(new MemoryStream(StartSheet.Template()));
        for (var index = 0; index < rows.Length; index++)
        {
            for (var column = 0; column < rows[index].Length; column++)
                workbook.Worksheet("Budget").Cell(index + 2, column + 1).Value = XLCellValue.FromObject(rows[index][column]);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static async Task<string> Token(HttpClient browser) => Regex.Match(
        await browser.GetStringAsync("/budget/start"),
        "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    private static Task<HttpResponseMessage> Upload(HttpClient browser, string token, byte[] bytes)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var content = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { file, "bestand", "start.xlsx" },
        };
        return browser.PostAsync("/budget/start?handler=Controleren", content);
    }

    private static async Task<string> Check(HttpClient browser, byte[] bytes)
    {
        var response = await Upload(browser, await Token(browser), bytes);
        response.EnsureSuccessStatusCode();
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> Save(HttpClient browser, string payload) =>
        await browser.PostAsync("/budget/start?handler=Opslaan", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["rijen"] = payload,
            ["__RequestVerificationToken"] = await Token(browser),
        }));

    private static string Payload(string page) => Regex.Match(page, "name=\"rijen\" value=\"([^\"]+)\"").Groups[1].Value;

    private static List<string> Totals(string page) => Regex
        .Matches(Regex.Replace(page, @"(?<=>)\s+|\s+(?=<)", ""), "<div class=\"r sum\">.*?</div>")
        .Select(match => match.Value)
        .ToList();

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
