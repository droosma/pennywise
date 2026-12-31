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
        ProposeOutside();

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

    [Theory]
    [InlineData(Coded, "<p>Diverse verzekeringen[^<]*</p>")]
    [InlineData("1000001", "</span></p>")]
    public async Task The_original_text_is_next_to_the_words_of_another_account(string text, string before)
    {
        var browser = await SignedIn();
        await Import(browser, Row("REF-900001", text));
        Store.ConfirmOwnAccounts([], [Company], "aad:test:sam");

        var page = await Get(browser, "/transacties/rekeningen");

        Assert.Matches($"{before}\\s*<details class=\"behind bank\">", page);
    }

    [Fact]
    public async Task What_belongs_together_and_what_is_still_to_come_show_no_reference_outside_what_the_bank_says()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-12-2026;EUR;Afschrijvingen;120,00;{Company};;Overschrijving;{Coded};;;REF-900001",
            $"{Bills};02-12-2026;EUR;Bijschrijvingen;120,00;NL00TEST0000000009;;Overschrijving;Terug {Coded};;;REF-900002");

        var together = await Get(browser, "/transacties/samen");

        Assert.Contains("aria-label=\"Diverse verzekeringen € 120,00, paid back by", WebUtility.HtmlDecode(together));
        Assert.DoesNotContain("Diverse verzekeringen Diverse verzekeringen", together);
        AssertNoCodes(together);

        var paid = Store.Unplaced().Single(payment => payment.Transaction.Amount < 0).Id;
        var came = Store.Unplaced().Single(payment => payment.Transaction.Amount > 0).Id;
        _host.Services.GetRequiredService<SettlementStore>().PaidFor(paid, "Kim", "aad:test:sam");

        var overview = await Get(browser, "/");
        var question = await Get(browser, $"/transacties/vragen?vraag={came}");

        Assert.Contains(">Diverse verzekeringen</a>", overview);
        Assert.Contains("Kim: Diverse verzekeringen, 1 December 2026", WebUtility.HtmlDecode(question));
        AssertNoCodes(overview);
        AssertNoCodes(question);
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

    [Theory]
    [InlineData("Voorbeeld Verzekeringen", "Premie", "Premie", "Money you pay to Voorbeeld Verzekeringen, under the same mandate as ‘Premie’")]
    [InlineData("Voorbeeld Verzekeringen", "1000001", "1000002", "Money you pay to Voorbeeld Verzekeringen, under the same mandate")]
    [InlineData("Sam Voorbeeld", "Premie", "Premie", "Money you pay to Premie, under the same mandate")]
    public async Task Two_mandates_with_the_same_words_are_still_described_differently(
        string name, string first, string second, string conditions)
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;20,00;{Company};{name};Incasso;{first};MND-TEST-001;{Creditor};R1",
            $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{Company};{name};Incasso;{second};MND-TEST-002;{Creditor};R2");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var mandate in new[] { "MND-TEST-001", "MND-TEST-002" })
            rules.Add(new Rule(0, null, Creditor, mandate, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains($"{conditions} (1 of 2 that read the same)", page);
        Assert.Contains($"{conditions} (2 of 2 that read the same)", page);
    }

    [Theory]
    [InlineData("Voorbeeld Water", "Money you pay to Voorbeeld Water, for all direct debits of this company")]
    [InlineData("Sam Voorbeeld", "Money you pay with creditor ID NL00ZZZ000000000001, for all direct debits of this company")]
    public async Task A_rule_for_a_creditor_id_without_a_mandate_covers_all_direct_debits_of_the_company(
        string name, string sentence)
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;20,00;{Company};{name};Incasso;Zorgpremie;MND-TEST-001;{Creditor};R1",
            $"{Bills};01-12-2026;EUR;Afschrijvingen;30,00;{Company};{name};Incasso;Autoverzekering;MND-TEST-002;{Creditor};R2");
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, null, Creditor, null, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains(sentence, page);
        Assert.DoesNotContain("Zorgpremie", page);
        Assert.DoesNotContain("Autoverzekering", page);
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
    public async Task A_rule_with_an_account_and_a_creditor_id_names_the_account_and_not_the_words_of_a_payment()
    {
        var browser = await SignedIn();
        await Import(browser, Row("R1", Coded));
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, Company, Creditor, null, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = await Get(browser, "/transacties/regels");

        Assert.Contains($"Money you pay to account {Company}, with creditor ID {Creditor}, for all direct debits of this company", page);
        Assert.DoesNotContain("to Diverse verzekeringen", page);
    }

    [Theory]
    [InlineData("Premie MND-TEST-001", "with ‘Premie’ and a number in the name or description")]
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
    public async Task A_payment_of_an_own_account_keeps_its_words_where_payments_belong_together()
    {
        const string words = "Vakantie voor de hele familie in de zomer aan zee";
        var browser = await SignedIn();
        Store.AddAccount(Company, "Savings", AccountKind.Pot, "joint");
        await Import(browser,
            $"{Bills};01-12-2026;EUR;Bijschrijvingen;120,00;{Company};Sam Voorbeeld;Overschrijving;{words};;;REF-900001",
            $"{Bills};02-12-2026;EUR;Afschrijvingen;120,00;NL00TEST0000000009;Voorbeeld Reizen;Overschrijving;Reis;;;REF-900002");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/samen"));

        Assert.Matches($"<bdi>Savings</bdi></p>\\s*<p>{words}</p>", page);
    }

    [Theory]
    [InlineData("/transacties/vragen/lijst")]
    [InlineData("/transacties/voorstellen")]
    public async Task The_original_text_is_next_to_the_title_of_a_payment(string path)
    {
        using var model = new FakeModelServer { Response = FakeModelServer.Http(503, "") };
        _host.Settings["Model:Url"] = model.Url.AbsoluteUri;
        _host.Settings["Model:Name"] = "Qwen";
        var browser = await SignedIn();
        await Import(browser, Row("REF-900001", Coded), Row("REF-900002", Coded));
        ProposeOutside(path.EndsWith("lijst", StringComparison.Ordinal) ? 50 : 95);

        var page = await Get(browser, path);

        Assert.Matches(
            path.EndsWith("lijst", StringComparison.Ordinal)
                ? "</a>\\s*<details class=\"behind bank\">"
                : "<small>due 1 December</small>\\s*<details class=\"behind bank\">",
            page);
    }

    [Fact]
    public async Task The_original_text_is_next_to_what_is_paid_back_and_what_is_still_to_come()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-12-2026;EUR;Afschrijvingen;120,00;{Company};Voorbeeld Reizen;Overschrijving;Reis;;;REF-900001",
            $"{Bills};02-12-2026;EUR;Bijschrijvingen;60,00;NL00TEST0000000009;Kim;Overschrijving;Terug;;;REF-900002");
        var paid = Store.Unplaced().Single(payment => payment.Transaction.Amount < 0).Id;
        var came = Store.Unplaced().Single(payment => payment.Transaction.Amount > 0).Id;
        _host.Services.GetRequiredService<SettlementStore>().PaidFor(paid, "Kim", "aad:test:sam");

        var overview = await Get(browser, "/");
        var question = await Get(browser, $"/transacties/vragen?vraag={came}");

        Assert.Matches("since [^<]*</span>\\s*<details class=\"behind bank\">", overview);
        Assert.Matches("still to come back</label>\\s*<details class=\"behind bank\">", question);
    }

    [Theory]
    [InlineData(false, "Money you pay to Voorbeeld Water, on the same account, for all direct debits of this company")]
    [InlineData(true, "Money you receive from Voorbeeld Water, on the same account, for all refunds of direct debits of this company")]
    public async Task A_rule_with_an_account_and_a_named_company_says_on_the_same_account(bool moneyIn, string sentence)
    {
        var browser = await SignedIn();
        var direction = moneyIn ? "Bijschrijvingen" : "Afschrijvingen";
        await Import(browser,
            $"{Bills};01-12-2026;EUR;{direction};20,00;{Company};Voorbeeld Water;Incasso;Water;MND-TEST-001;{Creditor};R1");
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, Company, Creditor, null, null, moneyIn, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains(sentence, page);
    }

    [Fact]
    public async Task Rules_without_a_mandate_that_read_the_same_are_numbered()
    {
        var browser = await SignedIn();
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;20,00;{Company};Sam Voorbeeld;Incasso;Premie MND-TEST-001;MND-TEST-001;{Creditor};R1",
            $"{Bills};01-12-2026;EUR;Afschrijvingen;30,00;{Company};Sam Voorbeeld;Incasso;Premie MND-TEST-002;MND-TEST-002;{Creditor};R2");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var text in new[] { "Premie MND-TEST-001", "Premie MND-TEST-002" })
            rules.Add(new Rule(0, null, null, null, text, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains("(1 of 2 that read the same)", page);
        Assert.Contains("(2 of 2 that read the same)", page);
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

    [Fact]
    public async Task A_search_for_the_reference_number_finds_the_payment()
    {
        var browser = await SignedIn();
        await Import(browser, Row("REF-900001", Coded), Row("REF-900002", "Something else", "NL00TEST0000000009"));

        var list = await Get(browser, "/transacties?zoek=REF-900001");

        Assert.Contains("1 payment</span>", list);
    }

    private void ProposeOutside(int chance = 95)
    {
        var question = Assert.Single(Core.Questions.Group(Store.Unplaced()
            .Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction))));
        _host.Services.GetRequiredService<ProposalStore>().Save(
            Core.Questions.Key(question), new Proposal(ProposalKind.Outside, [], chance, "gift"), "Qwen",
            DateTimeOffset.UnixEpoch, _host.Services.GetRequiredService<BudgetStore>().LastLineAddedOrStopped(), "en");
    }

    private static string Row(string reference, string text, string account = Company) =>
        $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{account};Sam Voorbeeld;Incasso;{text};MND-TEST-001;{Creditor};{reference}";

    private async Task<string> Import(HttpClient browser, params string[] rows)
    {
        var response = await TemporaryHost.Upload(browser, "/transacties/inlezen", string.Join('\n', [Header, .. rows]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static void AssertNoCodes(string page)
    {
        var shown = BankSays().Replace(page, "");
        Assert.All(new[] { "1000001", "1000002", "TST01122026", "MND-TEST-001", "REF-900001", "REF-900002" },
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

    [GeneratedRegex("<details class=\"behind bank[^\"]*\">.*?</details>", RegexOptions.Singleline)]
    private static partial Regex BankSays();
}
