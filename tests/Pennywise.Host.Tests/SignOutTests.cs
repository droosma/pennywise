using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class SignOutTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Stranger = "33333333-3333-3333-3333-333333333333";
    private const string ListedId = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string SignOutForm = "action=\"/afmelden\">";

    private readonly TemporaryHost _host = new();

    public SignOutTests() => _host.Settings["Auth:AllowedUsers:0"] = ListedId;

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData("/")]
    [InlineData("/budget")]
    [InlineData("/budget/regel")]
    [InlineData("/budget/inkomen")]
    [InlineData("/budget/geschiedenis")]
    [InlineData("/budget/start")]
    [InlineData("/transacties")]
    [InlineData("/transacties/regels")]
    [InlineData("/transacties/inlezen")]
    [InlineData("/transacties/rekeningen")]
    [InlineData("/transacties/vragen")]
    [InlineData("/instellingen")]
    [InlineData("/instellingen/toegang")]
    [InlineData("/aanmelden")]
    [InlineData("/Error")]
    public async Task Every_page_has_one_sign_out_form_with_a_token_and_the_name(string path)
    {
        var browser = await SignedIn(Listed);

        var page = await browser.GetStringAsync(path);

        AssertOneSignOut(page);
    }

    [Fact]
    public async Task The_refusal_page_has_one_sign_out_form()
    {
        var browser = await SignedIn(Stranger);

        AssertOneSignOut(await browser.GetStringAsync("/geen-toegang"));
    }

    [Theory]
    [InlineData("/aanmelden")]
    [InlineData("/Error")]
    public async Task Without_a_session_there_is_no_sign_out(string path)
    {
        var page = await _host.CreateBrowser().GetStringAsync(path);

        Assert.DoesNotContain(SignOutForm, page);
    }

    [Fact]
    public async Task After_sign_out_the_page_says_so_and_the_old_cookie_does_not_work()
    {
        var browser = _host.CreateBrowser();
        var cookie = Cookie(await _host.SignIn(browser, Listed));
        var other = await SignedIn(Listed);
        var copy = _host.CreateDefaultClient(new Uri("https://localhost"));
        copy.DefaultRequestHeaders.Add("Cookie", cookie);
        Assert.Contains(SignOutForm, await copy.GetStringAsync("/"));

        var signedOut = await TemporaryHost.Submit(browser, "/", "/afmelden");
        var page = await browser.GetStringAsync(signedOut.Headers.Location);

        Assert.Contains("You are signed out", page);
        Assert.Contains("Your Microsoft account itself stays signed in", page);
        Assert.Equal("/aanmelden", (await browser.GetAsync("/")).Headers.Location!.AbsolutePath);
        Assert.Equal("/aanmelden", (await copy.GetAsync("/")).Headers.Location!.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_signed_in_person_is_not_told_to_be_signed_out()
    {
        var browser = await SignedIn(Listed);

        Assert.DoesNotContain("You are signed out", await browser.GetStringAsync("/aanmelden?afgemeld=1"));
    }

    [Fact]
    public async Task A_sign_out_without_the_token_is_refused()
    {
        var browser = await SignedIn(Listed);

        var refused = await browser.PostAsync("/afmelden", new FormUrlEncodedContent([]));

        Assert.Equal("/aanmelden?fout=verlopen", refused.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_cookie_without_a_session_number_does_not_work()
    {
        var browser = _host.CreateDefaultClient(new Uri("https://localhost"));
        var format = _host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme).TicketDataFormat;
        var ticket = new AuthenticationTicket(
            new CurrentUser(ListedId, "Sam Voorbeeld").ToPrincipal("Microsoft"),
            CookieAuthenticationDefaults.AuthenticationScheme);
        browser.DefaultRequestHeaders.Add("Cookie", $"pennywise={format.Protect(ticket)}");

        Assert.Equal("/aanmelden", (await browser.GetAsync("/")).Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task A_sign_out_that_cannot_be_saved_shows_the_error_page_and_stays_signed_in()
    {
        _host.Environment = "Production";
        var browser = await SignedIn(Listed);
        await browser.GetStringAsync("/");
        using (var connection = _host.Services.GetRequiredService<Database>().Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE signed_out";
            command.ExecuteNonQuery();
        }

        var response = await TemporaryHost.Submit(browser, "/", "/afmelden");
        var page = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong", page);
        AssertOneSignOut(page);
    }

    private static void AssertOneSignOut(string page)
    {
        var form = Assert.Single(Regex.Matches(page, "<form[^>]*action=\"/afmelden\">.*?</form>", RegexOptions.Singleline)).Value;
        Assert.Contains("method=\"post\"", form);
        Assert.Contains("name=\"__RequestVerificationToken\"", form);
        Assert.Contains("Sam Voorbeeld</bdi>", form);
        Assert.Contains(">Sign out</button>", form);
    }

    private static string Cookie(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie")
        .Single(value => value.StartsWith("pennywise=", StringComparison.Ordinal))
        .Split(';')[0];

    private async Task<HttpClient> SignedIn(string objectId)
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, objectId);
        return browser;
    }
}
