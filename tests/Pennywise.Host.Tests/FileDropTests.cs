using System.Net;

namespace Pennywise.Host.Tests;

public sealed class FileDropTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";

    private readonly TemporaryHost _host = new();

    public FileDropTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData("/transacties/inlezen", "file", ".csv,text/csv", "CSV from Knab, at most 10 MB")]
    [InlineData("/budget/start", "bestand", ".xlsx", "Excel file (.xlsx), at most 5 MB")]
    public async Task An_upload_page_has_one_large_area_that_is_the_file_input_itself(
        string address, string field, string accept, string help)
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);

        var page = WebUtility.HtmlDecode(await browser.GetStringAsync(address));
        var styles = await browser.GetStringAsync("/app.css");

        var area = Assert.Single(page.Split("<label class=\"drop\">")[1..]).Split("</label>")[0];
        Assert.Contains("Drop your file here, or click to choose", area);
        Assert.Contains(help, area);
        Assert.Contains("File chosen", area);
        Assert.Contains($"<input type=\"file\" name=\"{field}\" accept=\"{accept}\" required>", area);
        Assert.DoesNotContain("<script", page);
        Assert.Contains(".drop:has(input:valid) .drop-chosen { visibility: visible; }", styles);
    }
}
