using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class EnglishPagesTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private const string Bills = "NL00TEST0123456789";
    private const string Shop = "NL00TEST0000000003";
    private const string ImportPage = "/transacties/inlezen";
    private const string QuestionsPage = "/transacties/vragen";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public EnglishPagesTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task The_transaction_and_settings_pages_have_no_Dutch_words()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", LineKind.Bill);
        var sewer = AddLine("Sewer", LineKind.Bill);
        AddLine("Repairs", LineKind.Reserve);
        AddLine("Insurance", LineKind.Bill);
        var pages = new List<string>();
        async Task Get(string url) => pages.Add(await Read(await browser.GetAsync(url)));
        async Task Send(Task<HttpResponseMessage> response)
        {
            var sent = await response;
            pages.Add(await Read(sent.StatusCode == HttpStatusCode.Redirect
                ? await browser.GetAsync(sent.Headers.Location)
                : sent));
        }

        await Get("/transacties");
        await Get("/transacties/regels");
        await Get("/transacties/rekeningen");
        await Get("/instellingen");
        await Get(ImportPage);
        await Get(QuestionsPage);
        await Send(TemporaryHost.Upload(browser, ImportPage, null));
        await Send(TemporaryHost.Upload(browser, ImportPage, Csv(Row("T1", "31-02-2026"))));
        await Send(TemporaryHost.Upload(browser, ImportPage, "Name\nSample"));
        await Send(TemporaryHost.Upload(browser, ImportPage, Csv(Row("T1", "01-11-2026"))));
        Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");
        await Send(TemporaryHost.Upload(browser, ImportPage, Csv(Row("T1", "01-11-2026"), Row("T2", "02-11-2026"))));
        await Send(TemporaryHost.Upload(browser, ImportPage, Csv(Row("T1", "03-11-2026"), Row("T3", "20-12-2026"))));
        await Send(TemporaryHost.Submit(browser, "/transacties/rekeningen", "/transacties/rekeningen",
            ("Number", Bills), ("Name", "Again"), ("Kind", "Pot"), ("Owner", "joint")));
        await Get("/transacties/rekeningen");
        await Get($"/transacties/eigen-rekeningen?number={Shop}");

        var ids = string.Join(',', Store.Unplaced().Select(row => row.Id));
        (string, string)[] split = [("ids", ids), ("Lines", $"{water}"), ("Lines", $"{sewer}")];
        await Get(QuestionsPage);
        await Get($"{QuestionsPage}/lijst");
        await Send(TemporaryHost.Submit(browser, ImportPage, QuestionsPage,
            [("ids", ids), ("Lines", $"{water}"), ("Reason", "gift")]));
        await Send(TemporaryHost.Submit(browser, ImportPage, QuestionsPage,
            [.. split, ($"Parts[{water}]", "10,00"), ($"Parts[{sewer}]", "10,00")]));
        await Send(TemporaryHost.Submit(browser, ImportPage, QuestionsPage, [.. split, ("Always", "true")]));
        var key = Regex.Match(pages[^1], "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        await Get($"{QuestionsPage}?split={key}");

        var payment = Store.Payments()[0].Id;
        await Get("/transacties");
        await Get($"/transacties/anders/{payment}");
        await Get($"/transacties/anders/{payment}?split=true");
        await Get("/transacties/regels");
        await Get($"/transacties/regels?weg={_host.Services.GetRequiredService<RuleStore>().All()[0].Id}");
        await Send(TemporaryHost.Submit(browser, ImportPage, $"{QuestionsPage}?handler=Undo", ("key", key)));
        await Send(TemporaryHost.Submit(browser, "/instellingen", "/instellingen", ("Seen", "0"), ("Buffer", "much")));
        var saved = await TemporaryHost.Submit(browser, "/instellingen", "/instellingen", ("Seen", "0"), ("Buffer", "100"));
        await Get(saved.Headers.Location!.ToString());
        await Send(TemporaryHost.Submit(browser, "/instellingen", "/instellingen", ("Seen", "0"), ("Buffer", "10")));
        await Get("/instellingen?fout=verlopen");
        await Get("/scenarios");
        var scenario = await TemporaryHost.Submit(browser, "/scenarios", "/scenarios", ("name", "Less"), ("start", "2027-01"));
        await Get(scenario.Headers.Location!.ToString());
        await Send(TemporaryHost.Submit(browser, "/scenarios", scenario.Headers.Location!.ToString(), ("Name", "")));

        var dutch = pages.SelectMany(page => DutchWord().Matches(Visible(page)).Select(match => match.Value)).Distinct();

        Assert.Empty(dutch);
    }

    [Fact]
    public async Task A_list_of_payments_has_one_row_per_payment_with_the_amount_in_its_own_column()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Household", AccountKind.Bills, "joint");

        var imported = await Read(await TemporaryHost.Upload(browser, ImportPage,
            Csv(Row("T1", "01-11-2026"), Row("T2", "02-11-2026"))));
        var asked = await Read(await browser.GetAsync(QuestionsPage));
        var listed = await Read(await browser.GetAsync("/transacties"));

        foreach (var page in new[] { imported, asked, listed })
            Assert.Equal(2, AmountCell().Count(page));
    }

    private static string Visible(string page) => Tag().Replace(KnabWord().Replace(page, " "), " ");

    private static string Csv(params string[] rows) => string.Join('\n', [Header, .. rows]);

    private static string Row(string reference, string date) =>
        $"{Bills};{date};EUR;Afschrijvingen;30,00;{Shop};Sample Water;Incasso;Instalment;;;{reference}";

    private long AddLine(string name, LineKind kind) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Home", name, null, kind, new AmountVersion(600m, Rhythm.Yearly, null)), User);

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

    [GeneratedRegex("“(Rekeningnummer|Transactiedatum|Valutacode|CreditDebet|Bedrag|Referentie|Bijschrijvingen|Afschrijvingen)”")]
    private static partial Regex KnabWord();

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(
        @"\b(de|het|een|en|van|niet|geen|niets|nog|wordt|zijn|je|dit|deze|er|bij|uit|voor|kies|vul|geef|opslaan|opgeslagen|" +
        @"bestand(en)?|inlezen|ingelezen|rekening(en|nummer)?|lastenrekening|spaarrekening|gezamenlijke?|bedrag|betaling(en)?|" +
        @"regels?|maand|jaar|naam|soort|toevoegen|nieuw|vragen|fouten|overboeking(en)?|posten|buiten|bekende?|periode|" +
        @"instellingen|verlopen|opnieuw|probeer)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex DutchWord();

    [GeneratedRegex("<(td|span) class=\"n amount\">")]
    private static partial Regex AmountCell();
}
