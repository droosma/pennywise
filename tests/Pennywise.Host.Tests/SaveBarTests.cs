using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class SaveBarTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private const string Bills = "NL00TEST0123456789";
    private const string Shop = "NL00TEST0000000003";
    private const string ImportPage = "/transacties/inlezen";
    private const string QuestionsPage = "/transacties/vragen";
    private const string AccountsPage = "/transacties/rekeningen";

    private const string File =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie\n" +
        $"{Bills};01-11-2026;EUR;Afschrijvingen;30,00;{Shop};Sample Water;Incasso;Instalment;;;T1";

    private readonly TemporaryHost _host = new();

    public SaveBarTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task A_split_that_is_not_saved_on_the_questions_page_has_a_save_button_for_its_form()
    {
        var browser = await SignedIn();
        var split = await ImportedWithTwoLines(browser);

        var page = await Read(await TemporaryHost.Submit(browser, QuestionsPage, QuestionsPage,
            [("ids", $"{Store.Unplaced().Single().Id}"), .. split]));

        AssertNotSaved(page, "pending");
    }

    [Fact]
    public async Task A_split_that_is_not_saved_on_the_place_page_has_a_save_button_for_its_form()
    {
        var browser = await SignedIn();
        var split = await ImportedWithTwoLines(browser);
        var url = $"/transacties/anders/{Store.Payments().Single().Id}";

        var page = await Read(await TemporaryHost.Submit(browser, url, url, split));

        AssertNotSaved(page, "pending");
    }

    [Fact]
    public async Task A_buffer_that_is_not_saved_has_a_save_button_for_its_form()
    {
        var browser = await SignedIn();

        Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");

        var page = await Read(await TemporaryHost.Submit(browser, AccountsPage, $"{AccountsPage}?handler=Buffer",
            ("seen", "0"), ("buffer", "much")));

        AssertNotSaved(page, "stays");
    }

    [Fact]
    public async Task An_account_that_is_not_saved_has_a_save_button_for_its_form()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");

        var page = await Read(await TemporaryHost.Submit(browser, AccountsPage, AccountsPage,
            ("Number", Bills), ("Name", "Again"), ("Kind", "Pot"), ("Owner", "joint")));

        AssertNotSaved(page, "account");
    }

    [Fact]
    public async Task A_file_of_an_unknown_account_has_a_save_button_for_its_form()
    {
        var browser = await SignedIn();

        var page = await Read(await TemporaryHost.Upload(browser, ImportPage, File));

        AssertNotSaved(page, "import");
    }

    [Fact]
    public async Task A_page_with_nothing_to_save_has_no_save_bar()
    {
        var browser = await SignedIn();
        await ImportedWithTwoLines(browser);

        foreach (var url in new[] { "/budget", AccountsPage, ImportPage })
        {
            var page = await Read(await browser.GetAsync(url));

            Assert.DoesNotContain("Not saved", page);
            Assert.DoesNotContain("savebar", page);
        }
    }

    [Fact]
    public async Task A_question_keeps_its_save_button_in_a_hidden_bar_until_more_lines()
    {
        var browser = await SignedIn();
        await ImportedWithTwoLines(browser);

        foreach (var url in new[] { QuestionsPage, $"/transacties/anders/{Store.Payments().Single().Id}" })
        {
            var page = await Read(await browser.GetAsync(url));

            Assert.DoesNotContain("Not saved", page);
            Assert.Contains("<div class=\"savebar\" hidden", page);
            Assert.Equal("answer", Assert.Single(SaveBarButton().Matches(page)).Groups["form"].Value);
            Assert.Single(Regex.Matches(page, "<form id=\"answer\""));
        }
    }

    private static void AssertNotSaved(string page, string form)
    {
        Assert.Contains("<span class=\"state\">Not saved</span>", page);
        Assert.DoesNotContain("<div class=\"savebar\" hidden", page);
        Assert.Equal(form, Assert.Single(SaveBarButton().Matches(page)).Groups["form"].Value);
        Assert.Single(Regex.Matches(page, $"<form id=\"{form}\""));
    }

    private async Task<(string, string)[]> ImportedWithTwoLines(HttpClient browser)
    {
        Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");
        var water = AddLine("Water");
        var sewer = AddLine("Sewer");
        await Read(await TemporaryHost.Upload(browser, ImportPage, File));
        return
        [
            ("Lines", $"{water}"), ("Lines", $"{sewer}"),
            ($"Parts[{water}]", "10,00"), ($"Parts[{sewer}]", "10,00"),
        ];
    }

    private long AddLine(string name) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(600m, Rhythm.Yearly, null)), User);

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex("<div class=\"savebar\"[^>]*>.*?<button form=\"(?<form>[^\"]*)\">", RegexOptions.Singleline)]
    private static partial Regex SaveBarButton();
}
