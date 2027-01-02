using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class BankWordsPageTests
{
    private const string SecondCreditor = "NL00ZZZ000000000002";
    private const string Other = "NL00TEST0000000009";

    [Fact]
    public async Task A_name_on_a_direct_debit_is_on_every_payment_of_the_creditor_id_also_of_a_later_file()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie november"));

        var saved = await Name(browser, FirstId(), "Insurance package");
        await Import(browser, Debit("R2", "Premie december"));
        var list = await Get(browser, "/transacties");

        Assert.Contains("Saved: this company is now called Insurance package.", saved);
        Assert.Equal(2, Count(list, "<strong>Insurance package</strong>"));
    }

    [Fact]
    public async Task A_name_on_a_refund_is_on_the_direct_debits_of_the_account_that_arrive_later()
    {
        var browser = await SignedIn();
        await Import(browser, Refund("R1"));

        await Name(browser, FirstId(), "Insurance package");
        await Import(browser, Debit("R2", "Premie"));
        var list = await Get(browser, "/transacties");
        var debit = await Get(browser, $"/transacties/anders/{Id("R2")}");

        Assert.Equal(2, Count(list, "<strong>Insurance package</strong>"));
        Assert.Contains("Name from other payments of this account", debit);
        Assert.DoesNotContain("value=\"Insurance package\"", debit);
    }

    [Fact]
    public async Task A_refund_says_that_its_name_comes_from_the_direct_debits()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Refund("R2"));

        await Name(browser, Id("R1"), "Insurance package");
        var refund = await Get(browser, $"/transacties/anders/{Id("R2")}");

        Assert.Contains("<strong>Insurance package</strong>", refund);
        Assert.Contains("Name from the direct debits of this company", refund);
    }

    [Fact]
    public async Task The_name_of_one_creditor_id_is_not_on_another_one_of_the_account_or_on_a_refund()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Debit("R2", "Water", SecondCreditor), Refund("R3"));

        await Name(browser, Id("R1"), "Insurance package");
        var list = await Get(browser, "/transacties");

        Assert.Equal(1, Count(list, "<strong>Insurance package</strong>"));
        Assert.Equal(2, Count(list, "<strong>Voorbeeld Verzekeringen</strong>"));
    }

    [Fact]
    public async Task Taking_away_a_name_removes_that_name_only()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Debit("R2", "Water", SecondCreditor, Other), Refund("R3"));
        await Name(browser, Id("R3"), "Refunds");
        await Name(browser, Id("R1"), "Insurance package");
        await Name(browser, Id("R2"), "Water company");

        var removed = await Name(browser, Id("R1"), "  ");

        Assert.Equal(new Dictionary<string, string> { [Company] = "Refunds", [SecondCreditor] = "Water company" },
            Store.PartyNames());
        Assert.Contains("Saved: your name is taken away. It is still called Refunds", removed);
    }

    [Fact]
    public async Task Taking_away_a_name_that_was_not_given_here_changes_nothing()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Refund("R2"));
        await Name(browser, Id("R1"), "Insurance package");

        var removed = await Name(browser, Id("R2"), "");

        Assert.Contains("Nothing changed: there was no name here to take away.", removed);
        Assert.Single(Store.PartyNames());
    }

    [Fact]
    public async Task A_payment_without_a_creditor_id_or_an_account_cannot_get_a_name()
    {
        var browser = await SignedIn();
        await Import(browser, $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;;Voorbeeld Winkel;Betaalautomaat;Kas;;;R1");

        var page = await Get(browser, $"/transacties/anders/{FirstId()}");
        var saved = await Name(browser, FirstId(), "Shop", "/transacties");

        Assert.DoesNotContain("Call this", page);
        Assert.Contains("Nothing is saved: this payment cannot get a name.", saved);
        Assert.Empty(Store.PartyNames());
    }

    [Fact]
    public async Task A_given_name_is_shown_as_text()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"));

        await Name(browser, FirstId(), "<script>x()</script>");
        var list = await Get(browser, "/transacties");

        Assert.Contains("<strong>&lt;script&gt;x()&lt;/script&gt;</strong>", list);
        Assert.DoesNotContain("<script>x", list);
    }

    [Fact]
    public async Task A_name_given_on_a_question_is_saved_and_the_question_shows_it()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"));
        var before = await Get(browser, "/transacties/vragen");

        var page = await Name(browser, FirstId(), "Insurance package", $"/transacties/vragen?vraag={FirstId()}");
        var list = await Get(browser, "/transacties?toon=te-doen");

        Assert.Contains("<summary>Call this</summary>", before);
        Assert.Contains("<strong>Insurance package</strong>", page);
        Assert.Contains("value=\"Insurance package\"", page);
        Assert.Contains("Insurance package<small", list);
    }

    [Theory]
    [InlineData("/transacties?toon=te-doen")]
    [InlineData("/transacties/voorstellen")]
    [InlineData("/transacties/rekeningen")]
    [InlineData("/transacties/regels")]
    public async Task The_given_name_is_on_every_page_with_the_payment(string path)
    {
        using var model = new Model.Tests.FakeModelServer { Response = Model.Tests.FakeModelServer.Http(503, "") };
        _host.Settings["Model:Url"] = model.Url.AbsoluteUri;
        _host.Settings["Model:Name"] = "Qwen";
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Debit("R2", "Premie"));
        ProposeOutside(path.EndsWith("te-doen", StringComparison.Ordinal) ? 50 : 95);
        if (path.EndsWith("rekeningen", StringComparison.Ordinal))
            Store.ConfirmOwnAccounts([], [Company], "aad:test:sam");
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, Company, null, null, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        await Name(browser, FirstId(), "Insurance package");
        var page = await Get(browser, path);

        Assert.Contains("Insurance package", page);
    }

    [Fact]
    public async Task The_payments_of_an_account_that_is_not_mine_show_the_given_name()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Debit("R2", "Premie"));
        Store.ConfirmOwnAccounts([], [Company], "aad:test:sam");

        await Name(browser, FirstId(), "Insurance package");
        var page = await Get(browser, "/transacties/rekeningen");

        Assert.Equal(2, Count(page, "<strong>Insurance package</strong>"));
        Assert.Contains("<strong><bdi>Insurance package</bdi></strong>", page);
    }

    [Fact]
    public async Task The_payments_of_an_offered_own_account_show_the_given_name()
    {
        var browser = await SignedIn();
        await Import(browser, Refund("R1"), Refund("R2"));

        await Name(browser, FirstId(), "Insurance package");
        var page = await Get(browser, $"/transacties/eigen-rekeningen?number={Company}");

        Assert.Equal(2, Count(page, "<strong>Insurance package</strong>"));
    }

    [Fact]
    public async Task The_payments_of_an_account_to_remove_show_the_given_name()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"), Debit("R2", "Premie"));
        await Name(browser, FirstId(), "Insurance package");
        var account = Store.AddAccount(Company, "Buffer", AccountKind.Pot, "joint");
        _host.Services.GetRequiredService<Importer>().PlaceUnplaced();

        var page = await Get(browser, $"/transacties/rekeningen?remove={account}");

        Assert.Equal(2, Count(page, "<strong>Insurance package</strong>"));
    }

    [Fact]
    public async Task Saving_a_name_on_an_open_split_keeps_the_split_open()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"));
        var budget = _host.Services.GetRequiredService<BudgetStore>();
        foreach (var name in new[] { "Water", "Power" })
            budget.AddLine(
                new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(10m, Rhythm.Monthly, null)),
                "aad:test:sam");
        var id = FirstId();
        var parts = budget.Lines().Select(line => (line.Id, -10m)).ToList();
        Assert.True(Store.Correct(Store.Payments().Single(), new Placement.OnLines(parts), null, "aad:test:sam"));

        var split = WebUtility.HtmlDecode(await Get(browser, $"/transacties/anders/{id}?split=true"));

        Assert.Contains($"name=\"back\" value=\"/transacties/anders/{id}?split=true&terug=%2Ftransacties\"", split);
    }

    [Fact]
    public async Task Two_mandate_rules_of_a_company_with_a_given_name_keep_their_words()
    {
        var browser = await SignedIn();
        await Import(browser,
            Debit("R1", "Zorgpremie", mandate: "MND-TEST-001"),
            Debit("R2", "Autoverzekering", mandate: "MND-TEST-002"));
        var rules = _host.Services.GetRequiredService<RuleStore>();
        foreach (var mandate in new[] { "MND-TEST-001", "MND-TEST-002" })
            rules.Add(new Rule(0, null, Creditor, mandate, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        await Name(browser, FirstId(), "Insurance package");
        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains("Money you pay to Insurance package, under the same mandate as ‘Zorgpremie’", page);
        Assert.Contains("Money you pay to Insurance package, under the same mandate as ‘Autoverzekering’", page);
    }

    [Fact]
    public async Task A_rule_on_a_creditor_id_without_a_mandate_shows_the_given_name()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"));
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, null, Creditor, null, null, false, new RuleTarget.Outside("gift")), "aad:test:sam");

        await Name(browser, FirstId(), "Insurance package");
        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties/regels"));

        Assert.Contains("Money you pay to Insurance package", page);
    }

    [Fact]
    public async Task An_expired_name_form_saves_nothing_and_says_so()
    {
        var browser = await SignedIn();
        await Import(browser, Debit("R1", "Premie"));

        var posted = await browser.PostAsync("/transacties/naam",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = $"{FirstId()}", ["name"] = "Shop" }));
        var redirected = await browser.GetAsync(posted.Headers.Location);
        var page = await Get(browser, redirected.Headers.Location!.OriginalString);

        Assert.Contains("The page had expired, so nothing is saved.", page);
        Assert.Empty(Store.PartyNames());
    }

    private long FirstId() => Store.Payments().Min(payment => payment.Id);

    private long Id(string reference) =>
        Store.Payments().Single(payment => payment.Transaction.Reference == reference).Id;

    private static int Count(string page, string text) => page.Split(text).Length - 1;

    private static string Debit(
        string reference, string text, string creditor = Creditor, string account = Company,
        string mandate = "MND-TEST-001") =>
        $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;{account};Voorbeeld Verzekeringen;Incasso;{text};{mandate};{creditor};{reference}";

    private static string Refund(string reference) =>
        $"{Bills};02-12-2026;EUR;Bijschrijvingen;5,00;{Company};Voorbeeld Verzekeringen;Overschrijving;Terug;;;{reference}";

    private async Task<string> Name(HttpClient browser, long id, string name, string? back = null)
    {
        var response = await TemporaryHost.Submit(browser, $"/transacties/anders/{id}", "/transacties/naam",
            ("id", $"{id}"), ("name", name), ("back", back ?? $"/transacties/anders/{id}"));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return WebUtility.HtmlDecode(await Get(browser, response.Headers.Location!.OriginalString));
    }
}
