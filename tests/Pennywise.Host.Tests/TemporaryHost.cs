using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Pennywise.Host.Tests;

public sealed partial class TemporaryHost : WebApplicationFactory<Program>
{
    public const string ClientId = "test-client";

    public string Folder { get; } = Directory.CreateTempSubdirectory("pennywise-test-").FullName;

    public FakeMicrosoft Microsoft { get; } = new();

    public Dictionary<string, string> Settings { get; } = new()
    {
        ["Auth:Microsoft:ClientId"] = ClientId,
        ["Auth:Microsoft:ClientSecret"] = "test-secret",
    };

    public string Environment { get; set; } = "Development";

    public TimeProvider? Time { get; set; }

    public ConcurrentQueue<(LogLevel Level, string Message)> Log { get; } = new();

    public HttpClient CreateBrowser(TimeSpan? timeout = null)
    {
        var browser = CreateDefaultClient(
            new Uri("https://localhost"), new ShortMessagesHandler(), new CookieContainerHandler());
        browser.Timeout = timeout ?? TimeSpan.FromMinutes(5);
        return browser;
    }

    public static string WithoutLinks(string html) => Regex.Replace(html, "</?a\\b[^>]*>", "");

    public void StopWhenStartFails(Action start)
    {
        try
        {
            start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public async Task StopWhenStartFails(Func<Task> start)
    {
        try
        {
            await start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static async Task<HttpResponseMessage> Submit(
        HttpClient browser, string page, string action, params (string Name, string Value)[] fields)
    {
        var html = await browser.GetStringAsync(page);
        var token = HiddenToken().Match(html);
        var form = fields.Select(field => KeyValuePair.Create(field.Name, field.Value))
            .Append(KeyValuePair.Create(token.Groups["name"].Value, token.Groups["value"].Value));

        return await browser.PostAsync(action, new FormUrlEncodedContent(form));
    }

    public static Task<HttpResponseMessage> Upload(
        HttpClient browser, string page, string? file, params (string Name, string Value)[] fields) =>
        UploadFiles(browser, page, file is null ? [] : [("knab.csv", file)], fields);

    public static async Task<HttpResponseMessage> UploadFiles(
        HttpClient browser, string page, IReadOnlyList<(string Name, string Content)> files,
        params (string Name, string Value)[] fields)
    {
        var html = await browser.GetStringAsync(page);
        var token = HiddenToken().Match(html);
        var form = new MultipartFormDataContent { { new StringContent(token.Groups["value"].Value), token.Groups["name"].Value } };
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        foreach (var (name, content) in files)
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name);

        return await browser.PostAsync(page, form);
    }

    public async Task<HttpResponseMessage> SignIn(HttpClient browser, string objectId, string returnUrl = "/")
    {
        Microsoft.Claims["oid"] = objectId;
        var challenge = await Submit(browser, "/aanmelden", "/aanmelden", ("returnUrl", returnUrl));
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var sent = Query(challenge.Headers.Location!);
        Microsoft.Nonce = sent["nonce"];

        return await browser.PostAsync("/signin-oidc", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["code"] = "test-code", ["state"] = sent["state"] }));
    }

    public static Dictionary<string, string> Query(Uri url) => url.Query.TrimStart('?').Split('&')
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.UseSetting("Data:Folder", Folder);
        foreach (var (key, value) in Settings)
            builder.UseSetting(key, value);

        builder.ConfigureLogging(logging => logging.AddProvider(new Recorder(Log)));
        builder.ConfigureTestServices(services =>
        {
            services.Configure<OpenIdConnectOptions>("Microsoft", options => options.BackchannelHttpHandler = Microsoft);
            if (Time is not null)
                services.AddSingleton(Time);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(Folder))
            Directory.Delete(Folder, recursive: true);
    }

    private sealed class Recorder(ConcurrentQueue<(LogLevel, string)> log) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Enqueue((logLevel, formatter(state, exception)));

        public void Dispose()
        {
        }
    }

    [GeneratedRegex("<input (?:type=\"hidden\" )?name=\"(?<name>__RequestVerificationToken)\" (?:type=\"hidden\" )?value=\"(?<value>[^\"]+)\"")]
    private static partial Regex HiddenToken();
}

public sealed class TestClock : TimeProvider
{
    public DateTimeOffset? Fixed { get; set; }

    public override DateTimeOffset GetUtcNow() => Fixed ?? base.GetUtcNow();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
