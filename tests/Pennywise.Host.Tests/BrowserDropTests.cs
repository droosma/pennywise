using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BrowserDropTests : IDisposable
{
    private const string FakeUser = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";
    private const string Bills = "NL00TEST0123456789";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private readonly string _files = Directory.CreateTempSubdirectory("pennywise-drop-").FullName;
    private readonly string _address;

    public BrowserDropTests()
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.Settings["Auth:AllowedUsers:0"] = FakeUser;
        _host.UseKestrel(0);
        _host.StartServer();
        var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _address = $"http://localhost:{new Uri(address).Port}";
        Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");
    }

    public void Dispose()
    {
        _host.Dispose();
        Directory.Delete(_files, recursive: true);
    }

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task Files_that_are_dropped_beside_the_box_are_imported_and_the_browser_stays_in_the_app()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");

        await chrome.Drop(5, 300, Write("a.csv", Csv("A1")), Write("b.csv", Csv("B1")), Write("photo.jpg", "not a statement"));
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Equal($"{_address}/transacties/inlezen", await chrome.Evaluate("location.href"));
        Assert.Contains("photo.jpg", await chrome.Evaluate("document.querySelector('.files').textContent"));
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task More_than_30_MB_in_one_go_is_read()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var large = Csv("A1").Replace("Instalment", new string('x', 9 * 1024 * 1024));

        await chrome.Drop(5, 300, [.. Enumerable.Range(1, 4).Select(number => Write($"{number}.csv", large))]);
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_file_that_is_dropped_on_another_page_does_not_leave_the_app()
    {
        await using var chrome = await SignedIn("/instellingen");
        await chrome.Evaluate("addEventListener('dragover', e => window.taken = `${e.defaultPrevented} ${e.dataTransfer.dropEffect}`)");

        await chrome.Drop(5, 300, Write("a.csv", Csv("A1")));
        await chrome.WaitFor("window.taken !== undefined");

        Assert.Equal("true none", await chrome.Evaluate("window.taken"));
        Assert.Equal($"{_address}/instellingen", await chrome.Evaluate("location.href"));
        Assert.Empty(Store.Unplaced());
    }

    private async Task<Chrome> SignedIn(string path)
    {
        var chrome = await Chrome.Start();
        await chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden?returnUrl={path}" });
        await chrome.WaitFor("document.readyState === 'complete' && document.querySelector('button[name=nep]') !== null");
        await chrome.Evaluate("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor($"location.pathname === '{path}' && document.readyState === 'complete'");

        return chrome;
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_files, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Csv(string reference) =>
        $"{Header}\n{Bills};01-12-2026;EUR;Afschrijvingen;10,00;NL00TEST0000000003;Sample Water;Incasso;Instalment;;;{reference}";
}
