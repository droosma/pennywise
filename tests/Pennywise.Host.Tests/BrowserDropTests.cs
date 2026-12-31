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
    public async Task Files_that_are_chosen_are_imported_without_the_Import_button()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");

        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")), Write("b.csv", Csv("B1")));
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_drop_before_the_new_account_is_filled_in_waits_and_still_names_the_left_out_file()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var file = Write("new.csv", UnknownCsv("N1"));
        await chrome.Drop(5, 300, file);
        await chrome.WaitFor("document.querySelector('fieldset') !== null && document.readyState === 'complete'");

        await chrome.Drop(5, 300, file, Write("photo.jpg", "not a statement"));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('Fill in')");
        var progress = await Progress(chrome);

        Assert.Equal("photo.jpg: not a CSV file, left out|1 file chosen. Fill in the account and press Import.", progress);
        Assert.Empty(Store.Unplaced());

        await chrome.Evaluate("document.querySelector('input[name=\"accounts[0].Name\"]').value = 'Sparen'");
        await chrome.Evaluate("document.querySelector('select[name=\"accounts[0].Kind\"]').value = 'Pot'");
        await chrome.Evaluate("document.querySelector('button[form=import]').click()");
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Contains("photo.jpg", await chrome.Evaluate("document.querySelector('.files').textContent"));
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_second_drop_while_the_new_account_is_not_filled_in_keeps_the_first_files()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Drop(5, 300, Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('fieldset') !== null && document.readyState === 'complete'");

        await chrome.Drop(5, 300, Write("a.csv", Csv("A1")));
        await chrome.Drop(5, 300, Write("b.csv", Csv("B1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('2 files')");

        Assert.Equal("a.csv,b.csv", await chrome.Evaluate("[...document.querySelector('input[type=file]').files].map(f => f.name)"));
    }

    [Fact]
    public async Task Files_that_are_chosen_while_an_import_runs_do_not_start_another_one()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Evaluate("document.querySelector('#import').addEventListener('submit', e => e.preventDefault())");
        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent !== ''");

        await chrome.Choose("input[type=file]", Write("b.csv", Csv("B1")));

        Assert.Equal("a.csv: importing…", await chrome.Evaluate("document.querySelector('.progress').textContent"));
    }

    [Fact]
    public async Task A_drop_without_a_CSV_file_says_that_nothing_is_imported()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");

        await chrome.Drop(5, 300, Write("photo.jpg", "not a statement"));
        await chrome.WaitFor("document.querySelector('.progress').textContent !== ''");

        Assert.Equal("photo.jpg: not a CSV file, left out|Nothing is imported.", await Progress(chrome));
    }

    [Fact]
    public async Task A_drop_of_more_than_20_files_says_that_nothing_is_imported()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");

        await chrome.Drop(5, 300, [.. Enumerable.Range(1, 21).Select(number => Write($"{number}.csv", Csv($"A{number}")))]);
        await chrome.WaitFor("document.querySelector('.progress').textContent !== ''");

        Assert.Equal("Choose at most 20 files at once. Nothing is imported.", await Progress(chrome));
        Assert.Empty(Store.Unplaced());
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

    private static Task<string> Progress(Chrome chrome) =>
        chrome.Evaluate("[...document.querySelectorAll('.progress li')].map(li => li.textContent).join('|')");

    private static string UnknownCsv(string reference) => Csv(reference).Replace(Bills + ";", "NL00TEST0000000006;");

    private string Write(string name, string content)
    {
        var path = Path.Combine(_files, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Csv(string reference) =>
        $"{Header}\n{Bills};01-12-2026;EUR;Afschrijvingen;10,00;NL00TEST0000000003;Sample Water;Incasso;Instalment;;;{reference}";
}
