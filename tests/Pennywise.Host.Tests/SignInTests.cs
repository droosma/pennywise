using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class SignInTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Stranger = "33333333-3333-3333-3333-333333333333";
    private const string ListedId = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private static readonly string[] Open = ["/health", "/aanmelden", "/afmelden", "/geen-toegang", "Error"];

    private readonly TemporaryHost _host = new();

    public SignInTests() => _host.Settings["Auth:AllowedUsers:0"] = ListedId.ToUpperInvariant().Replace("AAD", "aad");

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Every_endpoint_but_the_open_ones_needs_a_session()
    {
        var browser = _host.CreateBrowser();
        var endpoints = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints.Cast<RouteEndpoint>().ToList();

        foreach (var endpoint in endpoints.Where(endpoint => !Open.Contains(endpoint.RoutePattern.RawText)))
        {
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var response = await browser.SendAsync(new HttpRequestMessage(new HttpMethod(method), endpoint.RoutePattern.RawText));
                Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Redirect, HttpStatusCode.Unauthorized });
            }
        }

        Assert.All(Open, path => Assert.Contains(endpoints, endpoint => endpoint.RoutePattern.RawText == path));
    }

    [Fact]
    public async Task Every_endpoint_but_the_open_ones_refuses_an_account_that_is_not_on_the_list()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Stranger);
        var endpoints = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints.Cast<RouteEndpoint>().ToList();

        foreach (var endpoint in endpoints.Where(endpoint => !Open.Contains(endpoint.RoutePattern.RawText)))
        {
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET", "POST"])
            {
                var response = await browser.SendAsync(new HttpRequestMessage(new HttpMethod(method), endpoint.RoutePattern.RawText));
                Assert.Equal("/geen-toegang", response.Headers.Location?.AbsolutePath);
            }
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/budget?maand=1")]
    public async Task Without_a_session_a_page_leads_to_the_sign_in(string path)
    {
        var response = await _host.CreateBrowser().GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/aanmelden", response.Headers.Location!.AbsolutePath);
        Assert.Equal(path, TemporaryHost.Query(response.Headers.Location)["returnUrl"]);
    }

    [Fact]
    public async Task Microsoft_is_asked_for_a_code_with_only_the_name_and_the_id()
    {
        var response = await TemporaryHost.Submit(_host.CreateBrowser(), "/aanmelden", "/aanmelden");

        var url = response.Headers.Location!;
        Assert.StartsWith("https://login.microsoftonline.com/common/", url.ToString());
        var sent = TemporaryHost.Query(url);
        Assert.Equal("code", sent["response_type"]);
        Assert.Equal("openid+profile", sent["scope"].Replace(' ', '+'));
        Assert.DoesNotContain("x-client-SKU", sent.Keys);
    }

    [Fact]
    public async Task A_listed_account_gets_in_for_90_days_and_only_the_name_and_id_are_kept()
    {
        var browser = _host.CreateBrowser();

        var signedIn = await _host.SignIn(browser, Listed, "/budget");

        Assert.Equal("/budget", signedIn.Headers.Location!.OriginalString);
        var cookie = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"), value => value.StartsWith("pennywise=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("expires=", cookie);
        var ticket = _host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme)
            .TicketDataFormat.Unprotect(Uri.UnescapeDataString(cookie.Split(';')[0].Split('=', 2)[1]))!;
        Assert.Equal(
            [(ClaimTypes.NameIdentifier, ListedId), ("name", "Sam Voorbeeld")],
            ticket.Principal.Claims.Select(claim => (claim.Type, claim.Value)));
        Assert.DoesNotContain(ticket.Properties.Items.Values, value => value!.Contains("example.com", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/")).StatusCode);
        Assert.Equal(new User(ListedId, "Sam Voorbeeld", null), Users.Find(ListedId));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_host.Folder, "keys")));
    }

    [Fact]
    public async Task An_account_that_is_not_on_the_list_sees_its_id_and_no_email_address()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Stranger);

        var refused = await browser.GetAsync("/");
        var page = await browser.GetStringAsync("/geen-toegang");

        Assert.Equal("/geen-toegang", refused.Headers.Location!.AbsolutePath);
        Assert.Contains($"aad:{FakeMicrosoft.Tenant}:{Stranger}", page);
        Assert.Contains("Sam Voorbeeld", page);
        Assert.DoesNotContain("example.com", page);
        Assert.Null(Users.Find($"aad:{FakeMicrosoft.Tenant}:{Stranger}"));
    }

    [Fact]
    public async Task A_refused_account_is_in_the_log_once_per_sign_in_with_only_its_id()
    {
        var browser = _host.CreateBrowser();
        var warning = $"Refused account aad:{FakeMicrosoft.Tenant}:{Stranger}: it is not on the list";

        await _host.SignIn(browser, Stranger);
        await browser.GetStringAsync("/geen-toegang");
        await browser.GetStringAsync("/geen-toegang");

        Assert.Equal([warning], Refusals());

        await TemporaryHost.Submit(browser, "/geen-toegang", "/afmelden");
        await _host.SignIn(browser, Stranger);
        await browser.GetStringAsync("/geen-toegang");

        Assert.Equal([warning, warning], Refusals());
        Assert.DoesNotContain(_host.Log, entry => entry.Message.Contains("Sam", StringComparison.Ordinal));
        Assert.DoesNotContain(_host.Log, entry => entry.Message.Contains("example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_listed_account_is_not_in_the_log_as_refused()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);

        await browser.GetAsync("/geen-toegang");

        Assert.Empty(Refusals());
    }

    [Fact]
    public async Task A_refused_account_that_is_added_to_the_list_leaves_the_refusal_page()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Stranger);
        var refused = (await browser.GetAsync("/budget")).Headers.Location!;
        Users.Add($"aad:{FakeMicrosoft.Tenant}:{Stranger}", "", DateTimeOffset.UnixEpoch);

        var response = await browser.GetAsync(refused);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/budget", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_user_removed_from_the_table_is_refused_on_the_next_request()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/")).StatusCode);

        using (var connection = _host.Services.GetRequiredService<Database>().Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM app_user";
            command.ExecuteNonQuery();
        }

        var response = await browser.GetAsync("/");

        Assert.Equal("/geen-toegang", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task Signing_out_ends_the_session()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Stranger);

        var signedOut = await TemporaryHost.Submit(browser, "/geen-toegang", "/afmelden");

        Assert.Equal("/aanmelden", signedOut.Headers.Location!.OriginalString);
        Assert.Equal("/aanmelden", (await browser.GetAsync("/")).Headers.Location!.AbsolutePath);
    }

    [Theory]
    [InlineData("/aanmelden")]
    [InlineData("/afmelden")]
    public async Task A_form_without_its_token_says_that_the_page_expired(string action)
    {
        var browser = _host.CreateBrowser();

        var response = await browser.PostAsync(action, new FormUrlEncodedContent([]));
        var page = await browser.GetStringAsync(response.Headers.Location);

        Assert.Contains("De pagina was verlopen. Probeer het opnieuw.", page);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/\t/evil.example")]
    [InlineData("/evil.example/caf\u00e9")]
    public async Task A_return_address_elsewhere_is_refused(string returnUrl)
    {
        var browser = _host.CreateBrowser();

        var page = await browser.GetStringAsync($"/aanmelden?returnUrl={Uri.EscapeDataString(returnUrl)}");
        var signedIn = await _host.SignIn(browser, Listed, returnUrl);

        Assert.DoesNotContain("evil.example", page);
        Assert.Equal("/", signedIn.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("error=access_denied")]
    [InlineData("error=server_error&error_description=AADSTS50020")]
    public async Task A_refusal_by_Microsoft_shows_a_message_and_a_way_to_try_again(string refusal)
    {
        var browser = _host.CreateBrowser();
        var challenge = await TemporaryHost.Submit(browser, "/aanmelden", "/aanmelden", ("returnUrl", "/budget"));
        var state = TemporaryHost.Query(challenge.Headers.Location!)["state"];

        var response = await browser.GetAsync($"/signin-oidc?{refusal}&state={Uri.EscapeDataString(state)}");
        var page = await browser.GetStringAsync(response.Headers.Location);

        Assert.Contains("Het aanmelden bij Microsoft is niet gelukt. Probeer het opnieuw.", page);
        Assert.Contains("Aanmelden met Microsoft</button>", page);
        Assert.Contains("value=\"/budget\"", page);
    }

    [Theory]
    [InlineData("44444444-4444-4444-4444-444444444444", Listed)]
    [InlineData(FakeMicrosoft.Tenant, "not-an-id")]
    public async Task A_token_that_does_not_check_out_is_refused(string issuerTenant, string objectId)
    {
        _host.Microsoft.IssuerTenant = issuerTenant;

        var response = await _host.SignIn(_host.CreateBrowser(), objectId);

        Assert.Equal("/aanmelden?fout=geweigerd&returnUrl=%2F", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task When_Microsoft_cannot_be_reached_the_page_says_so()
    {
        _host.Microsoft.Unreachable = true;
        var browser = _host.CreateBrowser();

        var response = await TemporaryHost.Submit(browser, "/aanmelden", "/aanmelden");
        var page = await browser.GetStringAsync(response.Headers.Location);

        Assert.Contains("Microsoft is nu niet bereikbaar.", page);
    }

    [Theory]
    [InlineData("Auth:Microsoft:ClientId")]
    [InlineData("Auth:Microsoft:ClientSecret")]
    public async Task Without_an_app_registration_the_page_says_that_Microsoft_is_not_set_up(string missing)
    {
        _host.Settings.Remove(missing);

        var page = await _host.CreateBrowser().GetStringAsync("/aanmelden");

        Assert.Contains("Aanmelden met Microsoft is niet ingesteld.", page);
        Assert.DoesNotContain("<form", page);
    }

    [Fact]
    public void One_plain_value_in_the_allowed_users_fills_the_list()
    {
        _host.Settings.Remove("Auth:AllowedUsers:0");
        _host.Settings["Auth:AllowedUsers"] = ListedId;

        _host.CreateClient();

        Assert.Equal([new User(ListedId, "", null)], Users.All());
    }

    [Fact]
    public void A_wrong_entry_in_the_allowed_users_stops_the_start_with_the_reason()
    {
        _host.Settings["Auth:AllowedUsers:1"] = "sam@example.com";

        var error = Assert.Throws<InvalidOperationException>(() => _host.CreateClient());

        Assert.Contains("is not of the form aad:<tenant id>:<object id>", error.Message);
    }

    [Fact]
    public void The_allowed_users_do_not_refill_a_list_that_has_users()
    {
        var database = new Database(_host.Folder);
        Migrator.Run(database);
        new Users(database).Add("aad:kept", "Robin", DateTimeOffset.UnixEpoch);

        _host.CreateClient();

        Assert.Equal([new User("aad:kept", "Robin", null)], Users.All());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void The_fake_sign_in_is_refused_outside_a_Debug_build_in_Development(bool debugBuild, bool development)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Host.SignIn.CheckFakeLogin(true, debugBuild, development));

        Assert.Contains("Pennywise does not start", error.Message);
    }

    [Fact]
    public void With_the_fake_sign_in_on_outside_Development_the_host_does_not_start()
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.Environment = "Production";

        var error = Assert.Throws<InvalidOperationException>(() => _host.CreateClient());

        Assert.Contains("Auth:FakeLogin:Enabled", error.Message);
    }

#if DEBUG
    [Fact]
    public async Task The_fake_sign_in_gives_a_session_that_still_needs_the_list()
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        var browser = _host.CreateBrowser();

        var signedIn = await TemporaryHost.Submit(browser, "/aanmelden", "/aanmelden", ("nep", ""));

        Assert.Equal("/", signedIn.Headers.Location!.OriginalString);
        Assert.Equal("/geen-toegang", (await browser.GetAsync("/")).Headers.Location!.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/geen-toegang")).StatusCode);
    }
#else
    [Fact]
    public void In_a_Release_build_the_host_does_not_start_with_the_fake_sign_in()
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";

        Assert.Throws<InvalidOperationException>(() => _host.CreateClient());
    }
#endif

    [Fact]
    public async Task Without_the_setting_there_is_no_fake_sign_in()
    {
        var browser = _host.CreateBrowser();

        var page = await browser.GetStringAsync("/aanmelden");
        await TemporaryHost.Submit(browser, "/aanmelden", "/aanmelden", ("nep", ""));

        Assert.DoesNotContain("Nep-aanmelding", page);
        Assert.Equal("/aanmelden", (await browser.GetAsync("/")).Headers.Location!.AbsolutePath);
    }

    private IEnumerable<string> Refusals() => _host.Log
        .Where(entry => entry.Level == LogLevel.Warning && entry.Message.StartsWith("Refused", StringComparison.Ordinal))
        .Select(entry => entry.Message);

    private Users Users => _host.Services.GetRequiredService<Users>();
}
