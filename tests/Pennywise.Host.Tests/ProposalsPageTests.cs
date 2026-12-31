using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model.Tests;

namespace Pennywise.Host.Tests;

public sealed partial class ProposalsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/voorstellen";
    private const string QuestionsPage = "/transacties/vragen";
    private const string ImportPage = "/transacties/inlezen";
    private const string Bills = "NL00TEST0123456789";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private readonly FakeModelServer _server = new();

    public ProposalsPageTests()
    {
        _server.Response = FakeModelServer.Http(503, "");
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Settings["Model:Url"] = _server.Url.AbsoluteUri;
        _host.Settings["Model:Name"] = "Qwen";
    }

    public void Dispose()
    {
        _host.Dispose();
        _server.Dispose();
    }

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private ProposalStore Proposals => _host.Services.GetRequiredService<ProposalStore>();

    private IReadOnlyList<Rule> Rules => _host.Services.GetRequiredService<RuleStore>().All();

    [Fact]
    public async Task One_button_places_the_ticked_proposals_as_the_user_and_makes_their_rules()
    {
        var browser = await SignedIn();
        var lines = new[] { "Water", "Internet", "Power", "Dog", "Paper" }.Select(name => AddLine(name, 240m)).ToList();
        await Import(browser, [.. Enumerable.Range(1, 5).Select(party => Row($"R{party}", "01-11-2026", "20,00", party))]);
        for (var party = 1; party <= 5; party++)
            Propose(party, 90 + party, lines[party - 1]);

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Equal(5, Shown(listed).Count);
        Assert.Contains("5 proposals, 5 payments.", listed);
        Assert.Contains("Everything ticked is right", listed);
        Assert.Equal(5, Store.Unplaced().Count);
        Assert.Empty(Rules);

        var saved = await Approve(browser, Shown(listed), Without(listed, "Made Up 3"));

        Assert.Contains("Saved: 4 payments placed. 4 rules made.", saved);
        Assert.Contains("1 proposal without a tick: it is a question.", saved);
        Assert.Contains("There are no proposals to approve.", saved);
        Assert.Equal("R3", Assert.Single(Store.Unplaced()).Transaction.Reference);
        Assert.All(Store.Payments().SelectMany(payment => payment.Parts), part => Assert.NotNull(part.UserId));
        Assert.Equal(4, Rules.Count);
        Assert.Contains("Questions (1)</a>", saved);
        Assert.DoesNotContain("Qwen thinks", await Read(await browser.GetAsync(QuestionsPage)));

        await Import(browser, Row("N1", "01-12-2026", "20,00", 1));

        Assert.Equal("R3", Assert.Single(Store.Unplaced()).Transaction.Reference);
        var placed = Store.Payments().Single(payment => payment.Transaction.Reference == "N1").Parts;
        Assert.Equal(lines[0], Assert.Single(placed).LineId);
        Assert.NotNull(Assert.Single(placed).RuleId);
    }

    [Fact]
    public async Task One_payment_outside_the_budget_makes_no_rule_and_more_of_them_do()
    {
        var browser = await SignedIn();
        await Import(browser, Row("A1", "01-11-2026", "245,00", 1), Row("B1", "01-10-2026", "10,00", 2),
            Row("B2", "01-11-2026", "12,00", 2));
        Propose(1, 90, reason: "A made-up trip");
        Propose(2, 90, reason: "");

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Contains("Outside the budget", listed);
        Assert.Contains("1 payment, 1 November 2026", listed);
        Assert.Contains("2 payments from -€ 10,00 to -€ 12,00", listed);
        Assert.Contains("<li>1 October 2026 · <span class=\"n\">-€ 10,00</span> Term<details class=\"behind bank\">", listed);

        var saved = await Approve(browser, Shown(listed), Shown(listed));

        Assert.Contains("Saved: 3 payments placed. 1 rule made.", saved);
        Assert.Equal(new RuleTarget.Outside("Proposed by Qwen"), Assert.Single(Rules).Target);
    }

    [Fact]
    public async Task Each_payment_of_a_name_of_the_household_shows_its_own_words()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        Store.AddAccount("1000009", "Holiday", AccountKind.Pot, "joint");
        await Import(browser,
            $"{Bills};01-11-2026;EUR;Afschrijvingen;5,00;1000009;Made Up 1;Overboeking;Sparen;;;S1",
            Row("A1", "01-10-2026", "10,00", 1, "Vakantie"), Row("A2", "01-11-2026", "12,00", 1, "Cadeau"));
        Propose(1, 90);

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Contains("-€ 10,00</span> Vakantie<details class=\"behind bank\">", listed);
        Assert.Contains("-€ 12,00</span> Cadeau<details class=\"behind bank\">", listed);
    }

    [Fact]
    public async Task Several_lines_show_the_split_to_the_cent_and_the_texts_are_shown_as_text()
    {
        var browser = await SignedIn();
        var property = AddLine("Property tax", 200m);
        var sewer = AddLine("Sewer", 100m);
        await Import(browser, Row("T1", "02-11-2026", "100,00", 1, "<b>assessment</b>"));
        Propose(1, 95, "<i>sum of both</i>", property, sewer);

        var listed = await browser.GetStringAsync(Page);

        Assert.Contains("Split over 2 lines", WebUtility.HtmlDecode(listed));
        Assert.Contains("Property tax: <span class=\"n\">-", listed);
        Assert.Contains("-€ 66,67", WebUtility.HtmlDecode(listed));
        Assert.Contains("-€ 33,33", WebUtility.HtmlDecode(listed));
        Assert.Contains("&lt;b&gt;assessment&lt;/b&gt;", listed);
        Assert.Contains("&lt;i&gt;sum of both&lt;/i&gt;", listed);
        Assert.DoesNotContain("<i>sum", listed);
    }

    [Fact]
    public async Task A_proposal_for_a_line_that_was_stopped_is_not_in_the_list()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var before = await Read(await browser.GetAsync(Page));

        Budget.StopLine(line, new DateOnly(2026, 12, 1), User);
        var after = await Approve(browser, Shown(before), Shown(before));

        Assert.Contains("This list is not the same any more. Nothing is saved.", after);
        Assert.Contains("There are no proposals to approve.", after);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task The_second_person_to_press_sees_that_it_was_done_and_nothing_is_placed_twice()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(first, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var listed = await Read(await first.GetAsync(Page));

        await Approve(first, Shown(listed), Shown(listed));
        var page = await Approve(second, Shown(listed), Shown(listed));

        Assert.Contains("This was already done. Nothing is placed twice.", page);
        Assert.Single(Assert.Single(Store.Payments()).Parts);
        Assert.Single(Rules);
    }

    [Fact]
    public async Task A_group_that_is_not_in_the_list_is_refused_and_so_is_a_list_that_changed()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, line);
        Propose(2, 50, line);
        var listed = await Read(await browser.GetAsync(Page));
        var other = Store.Unplaced().Single(row => row.Transaction.Reference == "X1").Id;

        var invented = await Approve(browser, Shown(listed), [.. Shown(listed), $"{other}|made-up"]);

        Assert.Contains("This list is not the same any more. Nothing is saved.", invented);
        Assert.Equal(2, Store.Unplaced().Count);

        await Import(browser, Row("W2", "01-12-2026", "20,00", 1));
        var changed = await Approve(browser, Shown(listed), Shown(listed));

        Assert.Contains("This list is not the same any more. Nothing is saved.", changed);
        Assert.Equal(3, Store.Unplaced().Count);
        Assert.Empty(Rules);
    }

    [Fact]
    public async Task A_refusal_keeps_the_ticks_that_were_removed()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2),
            Row("Y1", "01-11-2026", "40,00", 3));
        for (var party = 1; party <= 3; party++)
            Propose(party, 95, line);
        var listed = await Read(await browser.GetAsync(Page));
        Assert.Equal(3, StillTicked(listed).Count);

        await Import(browser, Row("W2", "01-12-2026", "20,00", 1), Row("X2", "01-12-2026", "30,00", 2));
        var refused = await Approve(browser, Shown(listed), Without(listed, "Made Up 2"));

        Assert.Contains("This list is not the same any more. Nothing is saved.", refused);
        Assert.Equal(["Made Up 1", "Made Up 3"], StillTicked(refused).Order());
        Assert.Equal(3, Shown(refused).Count);
    }

    [Fact]
    public async Task A_tick_removed_from_a_group_that_changed_still_makes_it_a_question()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, line);
        Propose(2, 95, line);
        var listed = await Read(await browser.GetAsync(Page));

        await Import(browser, Row("X2", "01-12-2026", "30,00", 2));
        var saved = await Approve(browser, Shown(listed), Without(listed, "Made Up 2"));

        Assert.Contains("Saved: 1 payment placed. 1 rule made.", saved);
        Assert.Contains("1 proposal without a tick: it is a question.", saved);
        Assert.Contains("There are no proposals to approve.", saved);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_reason_that_changed_after_the_page_was_opened_is_refused()
    {
        var browser = await SignedIn();
        await Import(browser, Row("A1", "01-11-2026", "245,00", 1));
        Propose(1, 90, reason: "A made-up trip");
        var listed = await Read(await browser.GetAsync(Page));

        Propose(1, 90, reason: "A made-up gift");
        var refused = await Approve(browser, Shown(listed), Shown(listed));

        Assert.Contains("This list is not the same any more. Nothing is saved.", refused);
        Assert.Contains("A made-up gift", refused);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Without_a_model_the_order_after_an_import_has_no_proposals()
    {
        _host.Settings.Remove("Model:Url");
        _host.Settings.Remove("Model:Name");
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");

        var imported = await Read(await TemporaryHost.Upload(browser, ImportPage,
            string.Join('\n', Header, Row("W1", "01-11-2026", "20,00", 1))));

        Assert.Contains("First your own accounts, then the rest", imported);
        Assert.DoesNotContain("Proposals to approve", imported);
        Assert.Contains("Other questions: 1", imported);
    }

    [Fact]
    public async Task The_questions_page_offers_a_proposal_below_the_limit_and_saves_nothing()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2),
            Row("Y1", "01-11-2026", "40,00", 3));
        Propose(1, 72, line);
        Propose(2, 60, reason: "A made-up gift");
        Propose(3, 80, line);

        var ready = await Read(await browser.GetAsync(QuestionsPage));
        var onLine = await Read(await browser.GetAsync($"{QuestionsPage}?vraag={IdOf("W1")}"));
        var outside = await Read(await browser.GetAsync($"{QuestionsPage}?vraag={IdOf("X1")}"));

        Assert.DoesNotContain("(80%)", ready);
        Assert.Contains("1 proposal to approve at once", ready);
        Assert.Contains("Qwen thinks: Wonen · Water (72%)", onLine);
        Assert.Contains("the guess of Qwen", onLine);
        Assert.DoesNotContain($"value=\"{line}\" checked=\"checked\"", onLine);
        Assert.Contains("Qwen thinks: Outside the budget (60%)", outside);
        Assert.Contains("name=\"Reason\" value=\"A made-up gift\"", outside);
        Assert.Equal(3, Store.Unplaced().Count);
        Assert.Empty(Rules);
    }

    [Fact]
    public async Task A_line_that_fits_beside_a_wrong_guess_is_saved_alone()
    {
        var browser = await SignedIn();
        var guessed = AddLine("Water", 900m);
        var right = AddLine("Energy", 20m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 72, guessed);

        var asked = await Read(await browser.GetAsync(QuestionsPage));
        var id = IdOf("W1");
        await TemporaryHost.Submit(browser, QuestionsPage, QuestionsPage, ("ids", $"{id}"), ("Lines", $"{right}"));

        Assert.Contains("the guess of Qwen", asked);
        Assert.Contains("same amount", asked);
        Assert.DoesNotContain("checked=\"checked\"", asked[..asked.IndexOf("Not in the budget", StringComparison.Ordinal)]);
        Assert.Equal(right, Assert.Single(Assert.Single(Store.Payments()).Parts).LineId);
    }

    private long IdOf(string reference) => Store.Unplaced().Single(row => row.Transaction.Reference == reference).Id;

    [Fact]
    public async Task After_an_import_the_page_gives_the_order_with_the_numbers_and_says_the_model_is_away()
    {
        _host.Time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        Propose(Key(1), 95, "made up", line);

        var imported = await Read(await TemporaryHost.Upload(browser, ImportPage,
            string.Join('\n', Header, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2))));

        Assert.Contains("First your own accounts, then the proposals, then the rest", imported);
        Assert.Contains("No own accounts to confirm.", imported);
        Assert.Contains("Proposals to approve: 1", imported);
        Assert.Contains("Other questions: 1", imported);

        var worker = _host.Services.GetRequiredService<ProposalWorker>();
        for (var attempt = 0; attempt < 1000 && worker.State is not ModelState.Away; attempt++)
            await Task.Delay(10);

        var away = Assert.IsType<ModelState.Away>(worker.State);
        var expected = ModelWords.State(away, _host.Time)!;
        Assert.StartsWith("Model: not reachable since ", expected);
        Assert.Contains(expected, await Read(await browser.GetAsync(Page)));
    }

    [Fact]
    public void The_state_of_the_model_is_one_line_or_nothing()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 21, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);

        Assert.Equal("Model: busy, 12 of 43", ModelWords.State(new ModelState.Working(12, 43), time));
        Assert.Equal("Model: not reachable since 20:15",
            ModelWords.State(new ModelState.Away(new DateTimeOffset(2026, 12, 30, 20, 15, 0, TimeSpan.Zero)), time));
        Assert.Equal("Model: not reachable since 29 December 2026, 20:15",
            ModelWords.State(new ModelState.Away(new DateTimeOffset(2026, 12, 29, 20, 15, 0, TimeSpan.Zero)), time));
        Assert.Null(ModelWords.State(new ModelState.Ready(), time));
        Assert.Null(ModelWords.State(new ModelState.Off(), time));
    }

    [Fact]
    public async Task An_expired_form_says_to_try_again()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("The page had expired", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    private long AddLine(string name, decimal yearly) => Budget.AddLine(
        new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(yearly, Rhythm.EveryMonths(12), null)),
        User);

    private static string Counter(int party) => $"NL00TEST{party:0000000000}";

    private string Key(int party)
    {
        var open = _host.Services.GetRequiredService<OpenQuestions>().Payments()
            .Where(payment => payment.Transaction.CounterAccount == Counter(party))
            .DefaultIfEmpty(new OpenPayment(1, 1, new BankTransaction(Bills, "K", new DateOnly(2026, 11, 1), -1m,
                Counter(party), $"Made Up {party}", "Incasso", "Term", null, null)));

        return Questions.Key(Assert.Single(Questions.Group(open!)));
    }

    private void Propose(int party, int chance, params long[] lines) => Propose(Key(party), chance, "made up", lines);

    private void Propose(int party, int chance, string reason, params long[] lines) =>
        Propose(Key(party), chance, reason, lines);

    private void Propose(string key, int chance, string reason, params long[] lines) => Proposals.Save(
        key, new Proposal(lines.Length > 0 ? ProposalKind.Lines : ProposalKind.Outside, lines, chance, reason), "Qwen",
        DateTimeOffset.UnixEpoch, Budget.LastLineAddedOrStopped(), "en");

    private static string Row(string reference, string date, string amount, int party, string description = "Term") =>
        $"{Bills};{date};EUR;Afschrijvingen;{amount};{Counter(party)};Made Up {party};Incasso;{description};;;{reference}";

    private async Task Import(HttpClient browser, params string[] rows)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");

        await Read(await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows])));
    }

    private static List<string> Shown(string page) =>
        Ticked().Matches(page).Select(match => match.Groups["value"].Value).ToList();

    private static List<string> StillTicked(string page) => Ticked().Matches(page)
        .Where(match => match.Groups["tick"].Success)
        .Select(match => match.Groups["who"].Value)
        .ToList();

    private static List<string> Without(string page, string who) => Ticked().Matches(page)
        .Where(match => match.Groups["who"].Value != who)
        .Select(match => match.Groups["value"].Value)
        .ToList();

    private static async Task<string> Approve(HttpClient browser, List<string> shown, List<string> ticked) =>
        await Read(await Follow(browser, await TemporaryHost.Submit(browser, QuestionsPage, Page,
        [
            .. shown.Select(value => ("shown", value)),
            .. ticked.Select(value => ("ticked", value)),
        ])));

    private static async Task<HttpResponseMessage> Follow(HttpClient browser, HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Redirect ? await browser.GetAsync(response.Headers.Location) : response;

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

    [GeneratedRegex("name=\"ticked\" value=\"(?<value>[^\"]+)\"(?<tick> checked=\"checked\")? aria-label=\"(?<who>[^\"]+) is right\"")]
    private static partial Regex Ticked();
}
