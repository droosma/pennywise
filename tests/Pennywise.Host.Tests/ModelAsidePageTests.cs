using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model.Tests;

namespace Pennywise.Host.Tests;

public sealed class ModelAsidePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Joint = "NL00TEST0123456789";
    private const string Hanna = "NL00TEST0000000002";
    private const string Company = "NL00TEST0000000003";
    private const string Questions = "/transacties/vragen";
    private const string QuestionList = "/transacties?toon=te-doen";
    private const string Proposals = "/transacties/voorstellen";
    private const string Together = "/transacties/samen";
    private const string Import = "/transacties/inlezen";
    private const string Reason = "made-up guess";

    private readonly FakeModelServer _model = new() { Response = FakeModelServer.Http(503, "") };
    private readonly TemporaryHost _host = new();
    private int _references;

    public ModelAsidePageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Settings["Model:Url"] = _model.Url.AbsoluteUri;
        _host.Settings["Model:Name"] = "Qwen";
    }

    public void Dispose()
    {
        _host.Dispose();
        _model.Dispose();
    }

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private OpenQuestions Open => _host.Services.GetRequiredService<OpenQuestions>();

    [Fact]
    public async Task A_stored_guess_for_the_deposits_of_the_household_is_on_no_page()
    {
        var browser = await SignedIn("Sam");
        await Upload(browser, Enumerable.Range(1, 3)
            .Select(month => In($"02-{month:00}-2026", "600,00", Hanna, "Hr H Voorbeeld")).ToArray());
        Guess(92);

        foreach (var page in new[] { Questions, QuestionList, Proposals, Together })
            Assert.DoesNotContain(Reason, await Read(browser, page));

        Assert.Contains("Hanna: 3 deposits", await Read(browser, Together));
        Assert.Empty(Open.Questions());
        Assert.Contains("To do</span> <span class=\"count\">3</span></a>", await Read(browser, Questions));
    }

    [Theory]
    [InlineData(92)]
    [InlineData(50)]
    public async Task Money_in_of_the_household_is_asked_as_the_monthly_deposit_and_then_as_paid_back(int chance)
    {
        var browser = await SignedIn("Sam");
        await Upload(browser, In("02-12-2026", "37,00", Hanna, "Hr H Voorbeeld"));
        Guess(chance);

        var asked = await Read(browser, Questions);

        Assert.DoesNotContain(Reason, asked);
        Assert.DoesNotContain("thinks:", asked);
        var deposit = asked.IndexOf("Monthly deposit of <bdi>Hanna</bdi>", StringComparison.Ordinal);
        var paidBack = asked.IndexOf("value=\"Paid back to us\">Paid back</label>", StringComparison.Ordinal);
        Assert.True(deposit > 0 && paidBack > deposit && paidBack < asked.IndexOf("Not in the budget", StringComparison.Ordinal));
        Assert.DoesNotContain(Reason, await Read(browser, Proposals));
    }

    [Fact]
    public async Task With_two_persons_that_fit_the_question_offers_both()
    {
        var browser = await SignedIn("Henk");
        await Upload(browser, In("02-12-2026", "37,00", Hanna, "Hr H Voorbeeld"));
        Guess(92);

        var asked = await Read(browser, Questions);

        Assert.Contains("Monthly deposit of <bdi>Hanna</bdi>", asked);
        Assert.Contains("Monthly deposit of <bdi>Henk</bdi>", asked);
        Assert.DoesNotContain(Reason, await Read(browser, Proposals));
    }

    [Theory]
    [InlineData("Yes")]
    [InlineData("No")]
    public async Task A_payment_that_was_paid_back_gets_no_proposal_and_says_in_the_list_that_it_may_belong_together(string answer)
    {
        var browser = await SignedIn("Sam");
        await Upload(browser, Out("02-12-2026", "45,00", Company, "Parking Voorbeeldstad"),
            In("02-12-2026", "45,00", Hanna, "Hanna Voorbeeld"));
        Guess(92);
        var parking = Store.Unplaced().Single(payment => payment.Transaction.Amount < 0).Id;

        Assert.Contains("Parking Voorbeeldstad", await Read(browser, Together));
        var proposals = await Read(browser, Proposals);
        Assert.DoesNotContain("Parking Voorbeeldstad", proposals);
        Assert.DoesNotContain(Reason, proposals);
        var list = await Read(browser, QuestionList);
        Assert.Contains("Parking Voorbeeldstad", list);
        Assert.Contains("with Hanna Voorbeeld?", list);
        Assert.DoesNotContain(Reason, list);

        var direct = await Read(browser, $"{Questions}?vraag={parking}");
        Assert.Contains("Do these belong together?", direct);
        Assert.True(direct.IndexOf(">Yes</button>", StringComparison.Ordinal)
            < direct.IndexOf("class=\"question\"", StringComparison.Ordinal));
        Assert.Contains(">No</button>", direct);
        Assert.DoesNotContain(Reason, direct);

        var ask = Assert.Single(TogetherForms.Asks(direct));
        _ = answer == "Yes" ? await TogetherForms.Yes(browser, ask) : await TogetherForms.No(browser, ask);

        if (answer == "Yes")
        {
            Assert.Empty(Store.Unplaced());
            return;
        }

        Assert.DoesNotContain("Parking Voorbeeldstad", await Read(browser, Together));
        Assert.Contains("Parking Voorbeeldstad", await Read(browser, Proposals));
        Guess(50);
        Assert.Contains("Qwen thinks: Outside the budget (50%)", await Read(browser, $"{Questions}?vraag={parking}"));
    }

    [Fact]
    public async Task Each_open_payment_is_in_one_place_and_the_overview_names_each_place()
    {
        var browser = await SignedIn("Sam");
        _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine("joint", "House", "Water", null,
            LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null)), "aad:test:sam");
        await Upload(browser,
            Out("02-12-2026", "45,00", Company, "Parking Voorbeeldstad"),
            In("02-12-2026", "45,00", Hanna, "Hanna Voorbeeld"),
            Out("03-12-2026", "20,00", "NL00TEST0000000004", "Voorbeeld Water"),
            Out("04-12-2026", "300,00", "NL00TEST0000000005", "Voorbeeld Winkel"),
            In("05-12-2026", "37,00", "NL00TEST0000000006", "Hr S Voorbeeld"));
        Guess(92, "Voorbeeld Water");

        var together = Open.Unplaced().Count - Open.Payments().Count;
        var proposed = Open.Payments().Count - Open.Questions().Sum(question => question.Payments.Count);
        var asked = Open.Questions().SelectMany(question => question.Payments).Select(payment => payment.Id).ToList();

        Assert.Equal((2, 1, 2), (together, proposed, asked.Count));
        Assert.Contains("To do</span> <span class=\"count\">5</span></a>", await Read(browser, Questions));

        var account = Store.AddAccount("NL00TEST0000000099", "Bills", AccountKind.Bills, "joint");
        _host.Services.GetRequiredService<BalanceStore>().Add(new Balance(account, new DateOnly(2026, 12, 30), 500m, "aad:test:sam"));
        var overview = await Read(browser, "/");
        Assert.Contains("5 payments are still to do.", overview);
        Assert.Contains("1 group of payments may belong together.", overview);
        Assert.Contains("1 proposal waits for your answer.", overview);
    }

    private void Guess(int chance, string? only = null)
    {
        var budget = _host.Services.GetRequiredService<BudgetStore>();
        var open = Open.Unplaced().Where(payment => only is null || payment.Transaction.CounterName == only).ToList();
        foreach (var question in Core.Questions.Group(open)
            .Concat(open.SelectMany(payment => Core.Questions.Group([payment]))))
        {
            _host.Services.GetRequiredService<ProposalStore>().Save(Core.Questions.Key(question),
                new Proposal(ProposalKind.Outside, [], chance, Reason), "Qwen", DateTimeOffset.UnixEpoch,
                budget.LastLineAddedOrStopped(), "en");
        }
    }

    private async Task<HttpClient> SignedIn(string other)
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        var users = _host.Services.GetRequiredService<Users>();
        foreach (var person in new[] { "Hanna", other })
        {
            users.Add($"aad:test:{person}", $"{person} Voorbeeld", DateTimeOffset.UnixEpoch);
            users.SetPerson($"aad:test:{person}", person);
        }

        Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        return browser;
    }

    private string Row(string date, string direction, string amount, string counter, string name) =>
        $"{Joint};{date};EUR;{direction};{amount};{counter};{name};Online bankieren;;;;R{++_references}";

    private string Out(string date, string amount, string counter, string name) =>
        Row(date, "Afschrijvingen", amount, counter, name);

    private string In(string date, string amount, string counter, string name) =>
        Row(date, "Bijschrijvingen", amount, counter, name);

    private static async Task Upload(HttpClient browser, params string[] rows)
    {
        const string header =
            "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
            "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";
        var response = await TemporaryHost.Upload(browser, Import, string.Join('\n', [header, .. rows]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<string> Read(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));
}
