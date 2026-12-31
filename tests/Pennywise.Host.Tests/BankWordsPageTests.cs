using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model.Tests;

namespace Pennywise.Host.Tests;

public sealed partial class BankWordsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Bills = "NL00TEST0123456789";
    private const string Company = "NL00TEST0000000002";
    private const string Creditor = "NL00ZZZ000000000001";
    private const string Coded =
        "KENMERK 1000001 Diverse verzekeringen Verzamelnr. 1000002 Vvd. 01-12-2026 TST01122026";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public BankWordsPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    [Theory]
    [InlineData("/transacties")]
    [InlineData("/transacties/vragen")]
    [InlineData("/transacties/vragen/lijst")]
    [InlineData("/transacties/anders/1")]
    [InlineData("/transacties/regels")]
    public async Task No_page_shows_a_reference_or_a_mandate_number_outside_what_the_bank_says(string path)
    {
        var browser = await SignedIn();
        await Import(browser, Row("REF-900001", Coded));
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, Company, Creditor, "MND-TEST-001", null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = await Get(browser, path);

        AssertNoCodes(page);
    }

    [Fact]
    public async Task The_import_result_shows_no_reference_or_mandate_number_outside_what_the_bank_says()
    {
        var browser = await SignedIn();

        var imported = await Import(browser, Row("REF-900001", Coded));
        var again = await Import(browser, Row("REF-900001", Coded));

        Assert.Contains("Questions: 1", imported);
        Assert.Contains("Already known: 1", again);
        AssertNoCodes(imported);
        AssertNoCodes(again);
    }

    [Fact]
    public async Task The_proposals_page_shows_no_reference_or_mandate_number_outside_what_the_bank_says()
    {
        using var model = new FakeModelServer { Response = FakeModelServer.Http(503, "") };
        _host.Settings["Model:Url"] = model.Url.AbsoluteUri;
        _host.Settings["Model:Name"] = "Qwen";
        var browser = await SignedIn();
        await Import(browser, Row("REF-900001", Coded), Row("REF-900002", Coded));
        var question = Assert.Single(Core.Questions.Group(Store.Unplaced()
            .Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction))));
        _host.Services.GetRequiredService<ProposalStore>().Save(
            Core.Questions.Key(question), new Proposal(ProposalKind.Outside, [], 95, "gift"), "Qwen",
            DateTimeOffset.UnixEpoch, _host.Services.GetRequiredService<BudgetStore>().LastLineAddedOrStopped());

        var page = await Get(browser, "/transacties/voorstellen");

        Assert.Contains("Diverse verzekeringen", page);
        AssertNoCodes(page);
        Assert.DoesNotContain("REF-900002", BankSays().Replace(page, ""));
    }

    [Fact]
    public async Task The_page_of_own_accounts_shows_no_reference_outside_what_the_bank_says()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{Company};Sam Voorbeeld;Overschrijving;{Coded};;;REF-900001");

        var page = await Get(browser, $"/transacties/eigen-rekeningen?number={Company}");

        Assert.Contains("Diverse verzekeringen", page);
        AssertNoCodes(page);
    }

    [Fact]
    public async Task The_page_of_accounts_shows_no_reference_or_mandate_number_outside_what_the_bank_says()
    {
        var browser = await SignedIn();
        await Import(browser, Row("REF-900001", Coded));
        Store.ConfirmOwnAccounts([], [Company], "aad:test:sam");

        var page = await Get(browser, "/transacties/rekeningen");

        Assert.Contains("Diverse verzekeringen", page);
        AssertNoCodes(page);
    }

    [Fact]
    public async Task Two_mandates_of_one_creditor_are_described_each_by_its_own_payments()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;20,00;{Company};Sam Voorbeeld;Incasso;Zorgpremie;MND-TEST-001;{Creditor};R1",
            $"{Bills};01-12-2026;EUR;Afschrijvingen;30,00;{Company};Sam Voorbeeld;Incasso;Autoverzekering;MND-TEST-002;{Creditor};R2");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var mandate in new[] { "MND-TEST-001", "MND-TEST-002" })
            rules.Add(new Rule(0, null, Creditor, mandate, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = await Get(browser, "/transacties/regels");

        Assert.Contains("Money you pay to Zorgpremie, under the same mandate", page);
        Assert.Contains("Money you pay to Autoverzekering, under the same mandate", page);
    }

    [Fact]
    public async Task Two_mandates_of_a_company_with_a_given_name_stay_apart()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;20,00;{Company};Sam Voorbeeld;Incasso;Zorgpremie;MND-TEST-001;{Creditor};R1",
            $"{Bills};01-12-2026;EUR;Afschrijvingen;30,00;{Company};Sam Voorbeeld;Incasso;Autoverzekering;MND-TEST-002;{Creditor};R2");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var mandate in new[] { "MND-TEST-001", "MND-TEST-002" })
            rules.Add(new Rule(0, null, Creditor, mandate, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");
        Store.NameParty($"creditor:{Creditor}", "Insurance package");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains("Money you pay to Insurance package, under the same mandate as ‘Zorgpremie’", page);
        Assert.Contains("Money you pay to Insurance package, under the same mandate as ‘Autoverzekering’", page);
    }

    [Fact]
    public async Task A_name_given_on_a_refund_first_is_also_used_on_the_direct_debit()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", "Premium"), Refund("R2"));

        var saved = await Call(browser, "/transacties/vragen", RefundId(), "Insurer", "/transacties");

        var page = await Get(browser, saved);
        Assert.Contains("Saved: this company is now called Insurer, on every payment.", page);
        Assert.Equal(2, Regex.Matches(page, "<strong>Insurer</strong>").Count);
    }

    [Fact]
    public async Task A_name_given_on_a_refund_is_used_on_a_direct_debit_from_a_later_file()
    {
        var browser = await SignedIn();
        await Import(browser, Refund("R2"));
        await Call(browser, "/transacties/vragen", RefundId(), "Insurer", "/transacties");

        await Import(browser, Row("R1", "Premium"));

        Assert.Equal(2, Regex.Count(await Get(browser, "/transacties"), "<strong>Insurer</strong>"));
        var debit = Store.Payments().Single(payment => payment.Transaction.CreditorId == Creditor).Id;
        await Call(browser, "/transacties/vragen", debit, "Cover", "/transacties");
        Assert.Equal(2, Regex.Count(await Get(browser, "/transacties"), "<strong>Cover</strong>"));
        await Call(browser, "/transacties/vragen", debit, "", "/transacties");
        Assert.Empty(Store.PartyNames());
    }

    [Fact]
    public async Task Two_mandates_of_a_company_with_its_name_from_the_bank_stay_apart()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;20,00;{Company};Voorbeeld Verzekeringen;Incasso;Zorgpremie;MND-TEST-001;{Creditor};R1",
            $"{Bills};01-12-2026;EUR;Afschrijvingen;30,00;{Company};Voorbeeld Verzekeringen;Incasso;Autoverzekering;MND-TEST-002;{Creditor};R2");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var mandate in new[] { "MND-TEST-001", "MND-TEST-002" })
            rules.Add(new Rule(0, null, Creditor, mandate, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains("Money you pay to Voorbeeld Verzekeringen, under the same mandate as ‘Zorgpremie’", page);
        Assert.Contains("Money you pay to Voorbeeld Verzekeringen, under the same mandate as ‘Autoverzekering’", page);
    }

    [Fact]
    public async Task A_name_on_a_refund_of_an_account_with_several_companies_does_not_claim_every_payment()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", "Premium"),
            $"{Bills};01-12-2026;EUR;Afschrijvingen;8,00;{Company};Sam Voorbeeld;Incasso;Gym;MND-TEST-002;NL00ZZZ000000000009;R3",
            Refund("R2"));

        var saved = await Call(browser, "/transacties/vragen", RefundId(), "Collector", "/transacties");

        var page = await Get(browser, saved);
        Assert.Contains("Saved: this company is now called Collector.", page);
        Assert.Single(Regex.Matches(page, "<strong>Collector</strong>"));
    }

    [Fact]
    public async Task A_rule_on_a_text_keeps_its_numbers_and_capitals()
    {
        var browser = await SignedIn();
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var text in new[] { "Huur BOX 12", "Huur BOX 14" })
            rules.Add(new Rule(0, null, null, null, text, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains("with ‘Huur BOX 12’ in the name or description", page);
        Assert.Contains("with ‘Huur BOX 14’ in the name or description", page);
    }

    [Fact]
    public async Task A_name_is_given_once_and_used_everywhere_also_for_a_later_file()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", Coded));
        var id = Assert.Single(Store.Unplaced()).Id;
        var asked = await Get(browser, "/transacties/vragen");
        Assert.Contains("<strong>Diverse verzekeringen</strong><span class=\"n\">", asked);
        Assert.Contains("due 1 December", asked);
        Assert.Contains("to Diverse verzekeringen", asked);

        var saved = await Call(browser, "/transacties/vragen", id, "Insurance package", "/transacties/vragen");

        var after = await Get(browser, saved);
        Assert.Contains("Saved: this company is now called Insurance package, on every payment.", after);
        Assert.Contains("<strong>Insurance package</strong><span class=\"n\">", after);
        Assert.Contains("money you pay to Insurance package", after);
        Assert.DoesNotContain($"creditor ID {Creditor}", after);

        await Import(browser, Row("R2", "Premie", "NL00TEST0000000009"));

        var list = await Get(browser, "/transacties?zoek=insurance+pack");
        Assert.Contains("2 payments</span>", list);
        Assert.Equal(2, Regex.Count(list, "<strong>Insurance package</strong>"));
        Assert.Contains("<strong>Insurance package</strong><span class=\"n\">", await Get(browser, $"/transacties/anders/{id}"));

        await Call(browser, $"/transacties/anders/{id}", id, "", "/transacties");

        Assert.Empty(Store.PartyNames());
        Assert.Contains("<strong>Diverse verzekeringen</strong>", await Get(browser, "/transacties"));
    }

    [Fact]
    public async Task A_rule_with_an_account_and_a_creditor_id_still_says_that_it_needs_the_account()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", Coded));
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, Company, Creditor, null, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = await Get(browser, "/transacties/regels");

        Assert.Contains("Money you pay to Diverse verzekeringen, on the same account", page);
    }

    [Theory]
    [InlineData("Premie MND-TEST-001", "with ‘Premie’ in the name or description")]
    [InlineData("MND-TEST-001", "with the same text in the name or description")]
    public async Task A_rule_on_a_text_does_not_show_the_mandate_number(string text, string sentence)
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", "Premie MND-TEST-001"));
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, null, null, null, text, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains(sentence, page);
        Assert.DoesNotContain("mnd-test-001", BankSays().Replace(page, ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_given_name_is_also_on_the_page_of_own_accounts()
    {
        var browser = await SignedIn();
        await Import(browser, $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{Company};Sam Voorbeeld;Overschrijving;Vakantie;;;R1");
        Store.NameParty($"account:{Company}", "Holiday savings");

        var page = await Get(browser, $"/transacties/eigen-rekeningen?number={Company}");

        Assert.Contains("<strong>Holiday savings</strong>", page);
    }

    [Fact]
    public async Task The_original_text_is_on_the_page_as_text_only()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", "<script>alert(1)</script>"));

        var page = await Get(browser, "/transacties");

        Assert.Contains("<summary>What the bank says</summary>", page);
        Assert.Contains("<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>", page);
        Assert.DoesNotContain("<script>alert", page);
    }

    [Theory]
    [InlineData("/transacties/rekeningen")]
    [InlineData("/transacties/eigen-rekeningen?number=" + Company)]
    public async Task An_account_is_shown_with_its_given_name(string path)
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{Company};Sam Voorbeeld;Overschrijving;Savings;;;R1");
        Store.NameParty($"account:{Company}", "Holiday savings");
        if (path == "/transacties/rekeningen")
            Store.ConfirmOwnAccounts([], [Company], "aad:test:sam");

        var page = await Get(browser, path);

        Assert.Matches("(<bdi>Holiday savings</bdi>|Holiday savings</small>)", page);
    }

    [Fact]
    public async Task A_name_of_a_company_is_also_used_and_taken_away_on_its_refund()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", "Premium"), Refund("R2"));
        var refund = RefundId();
        Store.NameParty($"creditor:{Creditor}", "Insurer");
        Assert.Equal(2, Regex.Matches(await Get(browser, "/transacties"), "<strong>Insurer</strong>").Count);

        await Call(browser, "/transacties/vragen", refund, "Cover", "/transacties");
        Assert.Equal("Cover", Assert.Single(Store.PartyNames()).Value);

        await Call(browser, "/transacties/vragen", refund, "", "/transacties");
        Assert.Empty(Store.PartyNames());
    }

    [Fact]
    public async Task A_search_for_the_reference_number_finds_the_payment()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", Coded), Row("R2", "Something else", "NL00TEST0000000009"));

        var list = await Get(browser, "/transacties?zoek=1000001");

        Assert.Contains("1 payment</span>", list);
    }

    [Fact]
    public async Task A_name_for_a_payment_without_a_company_is_refused_and_says_so()
    {
        var browser = await SignedIn();
        await Import(browser, $"{Bills};01-12-2026;EUR;Afschrijvingen;5,00;;;Betaalautomaat;Kiosk;;;R1");
        var id = Assert.Single(Store.Unplaced()).Id;
        Assert.DoesNotContain("<summary>Call this</summary>", await Get(browser, "/transacties/vragen"));

        var saved = await Call(browser, "/transacties/vragen", id, "Kiosk", "https://example.test/away");

        Assert.StartsWith("/transacties?melding=", saved);
        Assert.Empty(Store.PartyNames());
    }

    private static string Row(string reference, string text, string account = Company) =>
        $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{account};Sam Voorbeeld;Incasso;{text};MND-TEST-001;{Creditor};{reference}";

    private static string Refund(string reference) =>
        $"{Bills};02-12-2026;EUR;Bijschrijvingen;5,00;{Company};Sam Voorbeeld;Overschrijving;Refund;;;{reference}";

    private long RefundId() => Store.Payments().Single(payment => payment.Transaction.CreditorId is null or "").Id;

    private async Task<string> Call(HttpClient browser, string page, long id, string name, string back)
    {
        var response = await TemporaryHost.Submit(browser, page, "/transacties/naam",
            ("id", $"{id}"), ("name", name), ("back", back));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    private async Task<string> Import(HttpClient browser, params string[] rows)
    {
        var response = await TemporaryHost.Upload(browser, "/transacties/inlezen", string.Join('\n', [Header, .. rows]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static void AssertNoCodes(string page)
    {
        var shown = BankSays().Replace(page, "");
        Assert.All(new[] { "1000001", "1000002", "TST01122026", "MND-TEST-001", "REF-900001" },
            code => Assert.DoesNotContain(code, shown));
    }

    private static Task<string> Get(HttpClient browser, string path) => browser.GetStringAsync(path);

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        return browser;
    }

    [GeneratedRegex("<details class=\"behind bank\">.*?</details>", RegexOptions.Singleline)]
    private static partial Regex BankSays();
}
