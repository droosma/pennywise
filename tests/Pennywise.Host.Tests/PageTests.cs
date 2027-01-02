using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class PageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";

    private readonly TemporaryHost _host = new();

    public PageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Without_a_budget_the_start_page_says_to_make_one_first()
    {
        var browser = await SignedIn();

        var page = await browser.GetStringAsync("/");

        Assert.Contains("<html lang=\"en\">", page);
        Assert.Contains("Make a budget first", page);
        Assert.Contains("href=\"/budget/start\"", page);
        Assert.Matches("aria-current=\"page\">(?:(?!</a>).)*>Overview</span></a>", page);
        Assert.Contains("<a class=\"place\" href=\"/budget\" title=\"Budget\">", page);
        Assert.Contains(">Transactions</span></a>", page);
        Assert.DoesNotContain("href=\"/instellingen\"", page);
        Assert.Contains("<a href=\"/instellingen/toegang\" title=\"Access\"", page);
    }

    [Fact]
    public async Task With_a_budget_the_start_page_shows_the_joint_costs_and_each_share()
    {
        var browser = await SignedIn();
        var store = _host.Services.GetRequiredService<BudgetStore>();
        store.AddLine(new NewLine("joint", "Wonen", "Huur", null, LineKind.Bill,
            new AmountVersion(1234.5m, Rhythm.Monthly, null)), "aad:test");
        store.AddIncome(new Income("Kim", 3000m, null), "aad:test");
        store.AddIncome(new Income("Robin", 2000m, null), "aad:test");

        var page = WebUtility.HtmlDecode(await browser.GetStringAsync("/"));

        Assert.DoesNotContain("Make a budget first", page);
        Assert.Contains("€ 1.234<small>,50</small>", page);
        Assert.Contains("€ 740<small>,70</small>", page);
        Assert.Contains("€ 493<small>,80</small>", page);
        Assert.Contains("href=\"/budget?van=joint\"", page);
        Assert.Contains("href=\"/budget\">Open the budget</a>", page);
        Assert.Contains("href=\"/transacties/inlezen\">Import a bank file</a>", page);
    }

    [Fact]
    public async Task With_a_budget_and_no_income_the_start_page_asks_for_the_incomes()
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine("joint", "Wonen", "Huur", null, LineKind.Bill,
            new AmountVersion(800m, Rhythm.Monthly, null)), "aad:test");

        var page = await browser.GetStringAsync("/");

        Assert.Contains("There is no income yet.", page);
        Assert.Contains("href=\"/budget/inkomen\"", page);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/aanmelden")]
    [InlineData("/Error")]
    public async Task A_page_has_the_security_headers_and_is_not_stored(string path)
    {
        var browser = await SignedIn();

        var response = await browser.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertSecurityHeaders(response);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Theory]
    [InlineData("/app.css", "text/css")]
    [InlineData("/icon.svg", "image/svg+xml")]
    public async Task The_style_and_the_icon_need_no_session(string path, string type)
    {
        var response = await _host.CreateBrowser().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
        AssertSecurityHeaders(response);
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/Error", true)]
    [InlineData("/aanmelden", false)]
    [InlineData("/geen-toegang", true)]
    public async Task A_page_loads_nothing_from_another_host(string path, bool signedIn)
    {
        if (path == "/geen-toegang")
            _host.Settings.Remove("Auth:AllowedUsers:0");
        var browser = signedIn ? await SignedIn() : _host.CreateBrowser();

        var page = await browser.GetStringAsync(path);
        var style = await browser.GetStringAsync("/app.css");

        var addresses = Address().Matches(page).Select(match => match.Groups[1].Value).ToList();
        Assert.Contains("/app.css", addresses);
        Assert.All(addresses, address => Assert.Matches("^/(?!/)", address));
        Assert.DoesNotContain("url(", style);
        Assert.DoesNotContain("@import", style);
    }

    [Fact]
    public async Task Outside_Development_an_error_shows_a_plain_page_without_a_stack_trace()
    {
        _host.Environment = "Production";
        var browser = await SignedIn();
        using (var connection = _host.Services.GetRequiredService<Database>().Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE app_user";
            command.ExecuteNonQuery();
        }

        var response = await browser.GetAsync("/");
        var page = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong", page);
        Assert.DoesNotContain("Exception", page);
        Assert.DoesNotContain("app_user", page);
        Assert.DoesNotContain("   at ", page);
        AssertSecurityHeaders(response);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal(
            "default-src 'self'; frame-ancestors 'none'; form-action 'self' https://login.microsoftonline.com",
            Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex("(?:href|src|action)=\"([^\"]*)\"")]
    private static partial Regex Address();
}
