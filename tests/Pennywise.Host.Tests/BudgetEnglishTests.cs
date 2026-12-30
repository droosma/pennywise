using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Excel;

namespace Pennywise.Host.Tests;

public sealed partial class BudgetEnglishTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();
    private readonly List<(string Name, string Page)> _pages = [];

    public BudgetEnglishTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task No_budget_page_has_Dutch_words_outside_quotes_of_the_start_sheet()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);

        foreach (var path in new[] { "/budget", "/budget/start", "/budget/start?fout=groot", "/budget/regel", "/budget/inkomen", "/budget/geschiedenis" })
            await Visit(browser, path);
        await Upload(browser, "a file that is no sheet", "not Excel"u8.ToArray());
        await Upload(browser, "a sheet with errors", Sheet("Gokje", "dag", "twelve"));
        var check = await Upload(browser, "a good sheet", Sheet("Teruggave", "week", 12));
        var saved = await TemporaryHost.Submit(browser, "/budget/start", "/budget/start?handler=Opslaan",
            [("rijen", Regex.Match(check, "name=\"rijen\" value=\"([^\"]+)\"").Groups[1].Value)]);
        await Visit(browser, saved.Headers.Location!.OriginalString);

        var store = _host.Services.GetRequiredService<BudgetStore>();
        var id = store.AddLine(new NewLine(BudgetView.Joint, "Home", "Water", "Fixed fee", LineKind.Reserve,
            new AmountVersion(30, Rhythm.EveryMonths(3), null)), User, "First note");
        store.ChangeAmount(id, new AmountVersion(40, Rhythm.EveryWeeks(4), new DateOnly(2027, 1, 1)), null, User);
        store.Rename(id, "Home", "Tap water", null, User);
        store.StopLine(id, new DateOnly(2028, 1, 1), User);
        store.StopLine(id, new DateOnly(2029, 1, 1), User);
        store.AddIncome(new Income("Kim", 2000, new DateOnly(2027, 3, 1)), User);

        foreach (var path in new[]
        {
            "/budget", "/budget?van=Robin", "/budget?datum=2000-01-01", "/budget?datum=2999-01-01",
            "/budget?datum=x&van=x", "/budget/start", "/budget/regel", $"/budget/regel/{id}", "/budget/inkomen",
            "/budget/geschiedenis", $"/budget/geschiedenis?regel={id}", "/budget/geschiedenis?regel=99&pagina=9",
            "/budget/regel?fout=verlopen", "/budget/regel/999",
        })
            await Visit(browser, path);

        await Post(browser, "/budget/regel", "/budget/regel", ("Seen", "0"), ("Amount", "x"), ("Every", "0"), ("Note", new string('a', 501)));
        await Post(browser, $"/budget/regel/{id}", $"/budget/regel/{id}", ("Seen", "0"), ("Amount", "5"), ("Every", "2"),
            ("Unit", "weeks"), ("Group", "Garden"), ("Name", "Hose"), ("From", "2027-01-01"));
        await Post(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Stop",
            ("Seen", $"{store.Changes().Where(change => change.LineId == id).Max(change => change.Id)}"), ("StopFrom", "2029-01-01"));
        await Post(browser, "/budget/inkomen", "/budget/inkomen", ("Seen", "0"), ("Amount", "1"));
        var seen = store.Changes().Where(change => change.Kind == ChangeKind.IncomeAdded).Max(change => change.Id);
        await Post(browser, "/budget/inkomen", "/budget/inkomen", ("Seen", $"{seen}"), ("Amount", "x"));
        await Post(browser, "/budget/inkomen", "/budget/inkomen", ("Seen", $"{seen}"), ("Owner", "Kim"),
            ("Amount", "2500"), ("From", "2027-02-01"));
        await Post(browser, "/budget/regel", "/budget/regel", ("Seen", "999"), ("Amount", "10"), ("Every", "1"),
            ("Unit", "months"), ("Kind", "Saving"), ("Group", "Home"), ("Name", "Roof"), ("Owner", "joint"), ("From", "2027-02-01"));

        var dutch = _pages
            .SelectMany(page => Dutch().Matches(Read(page.Page)).Select(match => $"{page.Name}: {match.Value}"))
            .Distinct()
            .ToList();
        Assert.Empty(dutch);
    }

    private static string Read(string page)
    {
        var labels = string.Join(' ', Regex.Matches(page, "aria-label=\"([^\"]*)\"").Select(match => match.Groups[1].Value));
        var text = $"{Regex.Replace(page, "<[^>]*>", " ")} {labels}";
        return StartSheetQuote().Replace(text, " ");
    }

    [GeneratedRegex(@"\b(niet|geen|kies|maand|regel|opslaan|bedrag|notitie|vanaf|groep|totaal|inkomen|jaar|weken)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Dutch();

    [GeneratedRegex("“(Budget|Inkomen|Van|Groep|Regel|Onderdeel|Soort|Bedrag|Elke|Eenheid|Gezamenlijk|Rekening|Reservering|Sparen|Teruggave|maand|jaar|week|=AFRONDEN\\(…;2\\))”")]
    private static partial Regex StartSheetQuote();

    private static byte[] Sheet(string kind, string unit, object amount)
    {
        using var workbook = new XLWorkbook(new MemoryStream(StartSheet.Template()));
        object[] row = ["Gezamenlijk", "Home", "Power", "", kind, amount, "", unit];
        for (var column = 0; column < row.Length; column++)
            workbook.Worksheet("Budget").Cell(2, column + 1).Value = XLCellValue.FromObject(row[column]);
        workbook.Worksheet("Inkomen").Cell(2, 1).Value = "Robin";
        workbook.Worksheet("Inkomen").Cell(2, 2).Value = 3000;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private async Task Visit(HttpClient browser, string path) =>
        _pages.Add((path, WebUtility.HtmlDecode(await (await browser.GetAsync(path)).Content.ReadAsStringAsync())));

    private async Task Post(HttpClient browser, string page, string action, params (string Name, string Value)[] fields)
    {
        var response = await TemporaryHost.Submit(browser, page, action, fields);
        if (response.StatusCode == HttpStatusCode.Redirect)
            await Visit(browser, response.Headers.Location!.ToString());
        else
            _pages.Add(($"post {action}", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync())));
    }

    private async Task<string> Upload(HttpClient browser, string name, byte[] bytes)
    {
        var token = Regex.Match(await browser.GetStringAsync("/budget/start"),
            "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var response = await browser.PostAsync("/budget/start?handler=Controleren", new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { file, "bestand", "start.xlsx" },
        });
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadAsStringAsync();
        _pages.Add((name, WebUtility.HtmlDecode(page)));
        return page;
    }
}
