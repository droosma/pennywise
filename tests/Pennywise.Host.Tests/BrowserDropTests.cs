using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class BrowserDropTests : IDisposable
{
    private const string FakeUser = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";
    private const string Bills = "NL00TEST0123456789";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private readonly string _files = Directory.CreateTempSubdirectory("pennywise-drop-").FullName;
    private string _address = "";

    private const long ServerLimit = 64 * 1024;

    private readonly SharedBrowser shared;

    public BrowserDropTests(SharedBrowser browser)
    {
        shared = browser;
        _host.StopWhenStartFails(() =>
        {
            _host.Settings["Auth:FakeLogin:Enabled"] = "true";
            _host.Settings["Auth:AllowedUsers:0"] = FakeUser;
            _host.UseKestrel(options =>
            {
                options.Limits.MaxRequestBodySize = ServerLimit;
                options.Listen(IPAddress.Loopback, 0);
            });
            _host.StartServer();
            var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            _address = $"http://localhost:{new Uri(address).Port}";
            Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");
        });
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

        Assert.Equal($"{_address}/transacties/inlezen", await chrome.Text("location.href"));
        Assert.Contains("photo.jpg", await chrome.Text("document.querySelector('.files').textContent"));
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
    public async Task A_new_account_and_its_payments_are_in_with_one_choice_of_the_file()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");

        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")), Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");

        Assert.Equal("true", await Hidden(chrome));
        Assert.Single(Store.Unplaced());

        await chrome.Text("document.querySelector('input[name=\"accounts[0].Name\"]').value = 'Sparen'");
        await chrome.Text("document.querySelector('select[name=\"accounts[0].Kind\"]').value = 'Pot'");
        await chrome.Text("document.querySelector('select[name=\"accounts[0].Owner\"]').value = 'joint'");
        await chrome.Text("document.querySelector('#import button:not([hidden], .plain)').click()");
        await chrome.WaitFor("document.querySelector('.newaccount') === null && document.querySelector('.files') !== null");

        Assert.Equal("Household …6789|Sparen …0006", await chrome.Text(
            "[...document.querySelectorAll('.files p.file strong')].map(name => name.textContent.trim()).join('|')"));
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_new_card_and_its_payments_are_in_with_one_choice_of_the_file()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        const string card =
            "\"Date\";\"Name / Description\";\"Transaction type\";\"Debit/credit\";\"Amount (EUR)\";\"Notifications\";\"Card number\"\n" +
            "\"2026-12-01\";\"Voorbeeld Sport\";\"Payment\";\"Debit\";\"64.95\";\"\";\"1234 **** **** 5678\"";

        await chrome.Choose("input[type=file]", Write("card.csv", card));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");
        Assert.Equal("true", await Hidden(chrome));
        Assert.Empty(Store.Unplaced());
        await chrome.Text("document.querySelector('input[name=\"cards[0].Name\"]').value = 'Card'");
        await chrome.Text("document.querySelector('#import button:not([hidden], .plain)').click()");
        await chrome.WaitFor("document.querySelector('.newaccount') === null && document.querySelector('.files') !== null");

        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Not_my_account_in_the_browser_leaves_the_file_out_and_keeps_the_other_result()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")), Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");

        await chrome.Text("document.querySelector('button[name=leave]').click()");
        await chrome.WaitFor("document.querySelector('.newaccount') === null && document.querySelector('.files') !== null");

        Assert.Equal("Done|Left out", await chrome.Text(
            "[...document.querySelectorAll('.files p.file > span')].map(status => status.textContent).join('|')"));
        Assert.Single(Store.Unplaced());
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task A_file_that_is_chosen_again_after_Not_my_account_is_asked_again()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var file = Write("new.csv", UnknownCsv("N1"));
        await chrome.Choose("input[type=file]", file);
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");
        await chrome.Text("document.querySelector('button[name=leave]').click()");
        await chrome.WaitFor("document.querySelector('.newaccount') === null && document.querySelector('.files') !== null");

        await chrome.Choose("input[type=file]", file);
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");

        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_second_import_on_the_result_page_shows_only_its_own_file()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")));
        await chrome.WaitFor("document.querySelector('.files') !== null");
        await chrome.Text("window.old = document.querySelector('.files')");

        await chrome.Choose("input[type=file]", Write("b.csv", Csv("B1")));
        await chrome.WaitFor("document.querySelector('.files') !== null && document.querySelector('.files') !== window.old");

        Assert.Equal("1", await chrome.Text("String(document.querySelectorAll('.files p.file').length)"));
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task Not_my_account_beside_a_refused_file_says_that_nothing_is_saved()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Choose("input[type=file]", Write("notes.csv", "Name\nSample"), Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");

        await chrome.Text("document.querySelector('button[name=leave]').click()");
        await chrome.WaitFor("document.querySelector('.newaccount') === null && document.querySelector('.files') !== null");

        Assert.Equal("Nothing is saved", await chrome.Text("document.querySelector('.files h2').textContent"));
        Assert.Empty(Store.Unplaced());
    }

    [Theory]
    [InlineData("Promise.reject(new TypeError('offline'))")]
    [InlineData("Promise.resolve(new Response('', { status: 500 }))")]
    public async Task An_import_that_gets_no_answer_says_so_and_takes_no_more_files(string answer)
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Text($"window.fetch = () => {answer}");

        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('did not answer')");

        Assert.Equal("a.csv: importing…|The import did not answer. Reload the page and choose the files again.", await Progress(chrome));

        await chrome.Choose("input[type=file]", Write("b.csv", Csv("B1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('b.csv')");

        Assert.Contains("b.csv: not imported, an import is already running", await Progress(chrome));
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task The_next_steps_show_after_Not_my_account_when_the_other_file_was_saved_before()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")), Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null");

        await chrome.Text("document.querySelector('button[name=leave]').click()");
        await chrome.WaitFor("document.querySelector('.newaccount') === null && document.querySelector('.files') !== null");

        Assert.Equal("true", await chrome.Text("String(document.querySelector('a[href=\"/transacties/vragen\"].button') !== null)"));
    }

    [Fact]
    public async Task A_refused_file_is_not_put_back_in_the_box_after_too_many_files()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Drop(5, 300, Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null && document.readyState === 'complete'");
        await chrome.Drop(5, 300, Write("photo.jpg", "not a statement"));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('Fill in')");

        await chrome.Drop(5, 300, [.. Enumerable.Range(1, 20).Select(number => Write($"{number}.csv", Csv($"A{number}")))]);
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('at most')");

        Assert.Equal("new.csv", await chrome.Text("[...document.querySelector('input[type=file]').files].map(f => f.name).join()"));
    }

    [Fact]
    public async Task A_drop_before_the_new_account_is_filled_in_waits_and_still_names_the_left_out_file()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var file = Write("new.csv", UnknownCsv("N1"));
        await chrome.Drop(5, 300, file);
        await chrome.WaitFor("document.querySelector('.newaccount') !== null && document.readyState === 'complete'");

        await chrome.Drop(5, 300, file, Write("photo.jpg", "not a statement"));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('Fill in')");
        var progress = await Progress(chrome);

        Assert.Equal("photo.jpg: not a CSV file, left out|1 file chosen. Fill in the account and press Add and import.", progress);
        Assert.Empty(Store.Unplaced());

        await chrome.Text("document.querySelector('input[name=\"accounts[0].Name\"]').value = 'Sparen'");
        await chrome.Text("document.querySelector('select[name=\"accounts[0].Kind\"]').value = 'Pot'");
        await chrome.Text("addEventListener('submit', () => sessionStorage.shown = [...document.querySelectorAll('.progress li')].map(li => li.textContent).join('|'))");
        await chrome.Text("document.querySelector('#import button:not([hidden], .plain)').click()");
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Equal("photo.jpg: not a CSV file, left out|new.csv: importing…", await chrome.Text("sessionStorage.shown"));
        Assert.Contains("photo.jpg", await chrome.Text("document.querySelector('.files').textContent"));
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_double_press_on_Import_stores_the_files_once_and_names_each_file_once()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var file = Write("new.csv", UnknownCsv("N1"));
        await chrome.Drop(5, 300, file);
        await chrome.WaitFor("document.querySelector('.newaccount') !== null && document.readyState === 'complete'");
        await chrome.Drop(5, 300, file, Write("b.csv", Csv("B1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('2 files')");

        await chrome.Text("document.querySelector('input[name=\"accounts[0].Name\"]').value = 'Sparen'");
        await chrome.Text("document.querySelector('select[name=\"accounts[0].Kind\"]').value = 'Pot'");
        await chrome.Text("window.sent = 0, window.real = fetch, window.fetch = (...request) => (window.sent++, window.real(...request))");
        await chrome.Text(
            "addEventListener('submit', () => { sessionStorage.shown = [...document.querySelectorAll('.progress li')].map(li => li.textContent).join('|') })");
        await chrome.Text("(button => { button.click(); button.click() })(document.querySelector('#import button:not([hidden], .plain)'))");
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Equal("1", await chrome.Text("String(window.sent)"));
        Assert.Equal("new.csv: importing…|b.csv: importing…", await chrome.Text("sessionStorage.shown"));
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task Files_that_are_dragged_over_the_page_are_counted_until_they_leave_it()
    {
        const string Feedback =
            "`${document.querySelector('.drop').classList.contains('dragging')} " +
            "${getComputedStyle(document.querySelector('.drop-over')).display} ${document.querySelector('.drop-over').textContent}`";
        await using var chrome = await SignedIn("/transacties/inlezen");
        string[] files = [Write("a.csv", Csv("A1")), Write("b.csv", Csv("B1"))];

        await chrome.Drag(5, 300, files, "dragEnter", "dragOver");
        await chrome.WaitFor("document.querySelector('.drop.dragging') !== null");

        Assert.Equal("true block Drop to import 2 files", await chrome.Text(Feedback));

        await chrome.Drag(-20, -20, files, "dragOver");
        await chrome.WaitFor("document.querySelector('.drop.dragging') === null");

        Assert.Equal("false none Drop to import 2 files", await chrome.Text(Feedback));
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_second_drop_while_the_new_account_is_not_filled_in_keeps_the_first_files()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Drop(5, 300, Write("new.csv", UnknownCsv("N1")));
        await chrome.WaitFor("document.querySelector('.newaccount') !== null && document.readyState === 'complete'");

        await chrome.Drop(5, 300, Write("a.csv", Csv("A1")));
        await chrome.Drop(5, 300, Write("b.csv", Csv("B1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('3 files')");

        Assert.Equal("new.csv,a.csv,b.csv", await chrome.Text("[...document.querySelector('input[type=file]').files].map(f => f.name)"));
    }

    [Fact]
    public async Task Files_that_are_chosen_or_dropped_while_an_import_runs_are_named_as_not_imported()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Text("document.querySelector('#import').addEventListener('submit', e => e.preventDefault())");
        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent !== ''");

        await chrome.Choose("input[type=file]", Write("b.csv", Csv("B1")));
        await chrome.Drop(5, 300, Write("c.csv", Csv("C1")));
        await chrome.WaitFor("document.querySelector('.progress').textContent.includes('c.csv')");

        Assert.Equal(
            "a.csv: importing…|b.csv: not imported, an import is already running|c.csv: not imported, an import is already running|" +
            "Did you stop this import? Reload the page and choose the files again.",
            await Progress(chrome));
    }

    [Fact]
    public async Task A_page_that_comes_back_with_the_Back_button_takes_the_next_files()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        await chrome.Text("document.querySelector('#import').addEventListener('submit', e => { e.preventDefault(); window.sent = (window.sent ?? 0) + 1 })");
        await chrome.Choose("input[type=file]", Write("a.csv", Csv("A1")));
        await chrome.WaitFor("window.sent === 1");

        await chrome.Text("dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }))");
        Assert.Equal("", await Progress(chrome));

        await chrome.Drop(5, 300, Write("b.csv", Csv("B1")));
        await chrome.WaitFor("window.sent === 2");

        Assert.Equal("b.csv: importing…", await Progress(chrome));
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
    public async Task Files_that_together_pass_the_limit_of_the_server_are_read()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var large = Csv("A1").Replace("Instalment", new string('x', (int)ServerLimit / 2));

        await chrome.Drop(5, 300, [.. Enumerable.Range(1, 4).Select(number => Write($"{number}.csv", large))]);
        await chrome.WaitFor("document.querySelector('.files') !== null");

        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_file_over_10_MB_is_named_as_not_saved_and_the_other_file_is_imported()
    {
        await using var chrome = await SignedIn("/transacties/inlezen");
        var large = Csv("L1").Replace("Instalment", new string('x', 10 * 1024 * 1024));

        await chrome.Drop(5, 300, Write("large.csv", large), Write("a.csv", Csv("A1")));
        await chrome.WaitFor("document.querySelector('.files') !== null");
        var result = await chrome.Text("document.querySelector('.files').textContent");

        Assert.Contains("large.csv", result);
        Assert.Contains("This file is larger than 10 MB", result);
        Assert.Contains("Household", result);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_file_that_is_dragged_over_the_box_of_the_start_sheet_is_not_blocked()
    {
        await using var chrome = await SignedIn("/budget/start");
        await chrome.Text("addEventListener('dragover', e => window.taken = `${e.target.type} ${e.defaultPrevented}`)");
        await chrome.Text("document.querySelector('input[type=file]').scrollIntoView({ block: 'center' })");
        var box = (await chrome.Text(
            "(r => `${r.x + r.width / 2} ${r.y + r.height / 2}`)(document.querySelector('input[type=file]').getBoundingClientRect())"))
            .Split(' ').Select(number => double.Parse(number, CultureInfo.InvariantCulture)).ToArray();

        await chrome.Drop(box[0], box[1], Write("start.xlsx", "not read before the button"));
        await chrome.WaitFor("window.taken !== undefined");

        Assert.Equal("file false", await chrome.Text("window.taken"));
        await chrome.WaitFor("document.querySelector('input[type=file]').files.length === 1");
    }

    [Fact]
    public async Task A_file_that_is_dropped_on_another_page_does_not_leave_the_app()
    {
        await using var chrome = await SignedIn("/transacties/regels");
        await chrome.Text("addEventListener('dragover', e => window.taken = `${e.defaultPrevented} ${e.dataTransfer.dropEffect}`)");

        await chrome.Drop(5, 300, Write("a.csv", Csv("A1")));
        await chrome.WaitFor("window.taken !== undefined");

        Assert.Equal("true none", await chrome.Text("window.taken"));
        Assert.Equal($"{_address}/transacties/regels", await chrome.Text("location.href"));
        Assert.Empty(Store.Unplaced());
    }

    private async Task<Tab> SignedIn(string path)
    {
        var chrome = await shared.Browser.NewTab();
        await chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden?returnUrl={path}" });
        await chrome.WaitFor("document.readyState === 'complete' && document.querySelector('button[name=nep]') !== null");
        await chrome.Text("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor($"location.pathname === '{path}' && document.readyState === 'complete'");

        return chrome;
    }

    private static Task<string> Hidden(Tab chrome) =>
        chrome.Text("String(!document.querySelector('.drop').checkVisibility())");

    private static Task<string> Progress(Tab chrome) =>
        chrome.Text("[...document.querySelectorAll('.progress li')].map(li => li.textContent).join('|')");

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
