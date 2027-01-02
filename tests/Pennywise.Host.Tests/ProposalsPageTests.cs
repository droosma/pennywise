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
    public async Task What_the_app_knows_from_earlier_payments_goes_before_a_sure_proposal_of_the_model()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        var power = AddLine("Power", 240m);
        await Import(browser, Row("W1", "01-10-2026", "20,00", 1), Row("W2", "01-11-2026", "20,00", 1));
        foreach (var payment in Store.Unplaced())
            Store.Place(payment.Id, new Placement.OnLines([(water, -20m)]), new PlacedBy.Person(User));
        await Import(browser, Row("W3", "01-12-2026", "20,00", 1));
        Propose(1, 95, power);

        var listed = await Read(await browser.GetAsync(Page));
        var todo = await Read(await browser.GetAsync("/transacties?toon=te-doen"));

        Assert.Empty(Asks(listed));
        Assert.Matches(">Water</button>\\s*<small class=\"muted\">2 of 2 times</small>", todo);
    }

    [Fact]
    public async Task Nothing_is_chosen_when_the_page_opens_and_nothing_changes_when_the_user_leaves()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, line);
        Propose(2, 95, line);

        var listed = await Read(await browser.GetAsync(Page));
        await Read(await browser.GetAsync(QuestionsPage));

        Assert.Contains("2 proposals. Every answer is saved at once.", listed);
        Assert.Equal(2, Asks(listed).Count);
        Assert.DoesNotContain("checkbox", listed);
        Assert.DoesNotContain("checked", listed);
        Assert.DoesNotContain("savebar", listed);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Empty(Rules);
        Assert.Equal(2, Asks(await Read(await browser.GetAsync(Page))).Count);
    }

    [Fact]
    public async Task Yes_places_only_the_payments_of_that_proposal_as_the_user_and_makes_its_rule()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        var power = AddLine("Power", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, water);
        Propose(2, 95, power);
        var listed = await Read(await browser.GetAsync(Page));

        var saved = await Answer(browser, Ask(listed, "Made Up 1"), "yes");

        Assert.Contains("Made Up 1</bdi>: Wonen · Water</p>", saved);
        Assert.Equal("Made Up 2: Wonen · Power", Assert.Single(Asks(saved)).Label);
        Assert.Equal("X1", Assert.Single(Store.Unplaced()).Transaction.Reference);
        var part = Assert.Single(Store.Payments().SelectMany(payment => payment.Parts));
        Assert.Equal(water, part.LineId);
        Assert.NotNull(part.UserId);
        Assert.Single(Rules);

        await Import(browser, Row("N1", "01-12-2026", "20,00", 1));

        var placed = Store.Payments().Single(payment => payment.Transaction.Reference == "N1").Parts;
        Assert.NotNull(Assert.Single(placed).RuleId);
    }

    [Fact]
    public async Task Undo_after_yes_takes_back_the_payments_and_the_rule_and_brings_the_proposal_back()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var saved = await Answer(browser, Ask(await Read(await browser.GetAsync(Page)), "Made Up 1"), "yes");

        var undone = await Undo(browser, saved, "Made Up 1");

        Assert.Single(Asks(undone));
        Assert.Single(Store.Unplaced());
        Assert.Empty(Rules);
        Assert.Single(Asks(await Read(await browser.GetAsync(Page))));
    }

    [Fact]
    public async Task A_second_undo_of_the_same_answer_keeps_the_page_and_its_other_answers()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, water);
        Propose(2, 95, water);
        var first = await Answer(browser, Ask(await Read(await browser.GetAsync(Page)), "Made Up 1"), "yes");
        var both = await Answer(browser, Ask(first, "Made Up 2"), "yes");
        await Undo(browser, both, "Made Up 1");

        var again = await Undo(browser, both, "Made Up 1");

        Assert.DoesNotContain("This page is old.", again);
        Assert.Contains("aria-label=\"Undo Made Up 2:", again);
        Assert.Single(Asks(again));
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Each_something_else_link_names_its_payment()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, water);
        Propose(2, 95, water);

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Contains("aria-label=\"Something else for Made Up 1\"", listed);
        Assert.Contains("aria-label=\"Something else for Made Up 2\"", listed);
    }

    [Fact]
    public async Task No_keeps_the_question_and_the_proposal_does_not_come_back_until_undo()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);

        var said = await Answer(browser, Ask(await Read(await browser.GetAsync(Page)), "Made Up 1"), "no");

        Assert.Contains("Made Up 1</bdi>: back to the questions", said);
        Assert.Contains("Nothing is left to answer here.", said);
        Assert.Single(Store.Unplaced());
        Assert.Empty(Rules);
        Assert.Contains("There are no proposals to answer.", await Read(await browser.GetAsync(Page)));
        Assert.DoesNotContain("Qwen thinks", await Read(await browser.GetAsync(QuestionsPage)));

        var undone = await Undo(browser, said, "Made Up 1");

        Assert.Single(Asks(undone));
        Assert.Single(Asks(await Read(await browser.GetAsync(Page))));
    }

    [Fact]
    public async Task Something_else_opens_that_question_and_comes_back_to_the_list_where_undo_brings_it_back()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        var power = AddLine("Power", 360m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, water);
        Propose(2, 95, water);
        var listed = await Read(await browser.GetAsync(Page));
        var id = IdOf("X1");
        var link = Else().Matches(listed).Select(match => match.Groups["href"].Value)
            .Single(href => href.Contains($"vraag={id}&", StringComparison.Ordinal));

        var question = await Read(await browser.GetAsync(link));
        var back = Back().Match(question).Groups["value"].Value;
        var response = await TemporaryHost.Submit(browser, link, QuestionsPage,
            ("ids", $"{id}"), ("Lines", $"{power}"), ("terug", back));
        var returned = await Read(await Follow(browser, response));

        Assert.Contains("Back to the proposals", question);
        Assert.Contains("Made Up 2", question);
        Assert.StartsWith($"{Page}?bezoek=", response.Headers.Location!.OriginalString);
        Assert.Contains("Made Up 2</bdi>: Wonen · Power</p>", returned);
        Assert.Single(Asks(returned));
        Assert.Equal("W1", Assert.Single(Store.Unplaced()).Transaction.Reference);

        var undone = await Undo(browser, returned, "Made Up 2");

        Assert.Equal(2, Asks(undone).Count);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_bill_divided_from_something_else_comes_back_to_the_list()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, water);
        var (redirected, returned) = await DivideFromSomethingElse(browser, water);

        Assert.StartsWith($"{Page}?bezoek=", redirected.Headers.Location!.OriginalString);
        Assert.Contains("✓</span> Saved: Made Up 1 is divided over 1 part.</p>", returned);
        Assert.DoesNotContain("answered already", returned);
        Assert.DoesNotContain("not proposed any more", returned);
        Assert.Empty(Asks(returned));
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task What_a_divided_bill_says_has_one_paragraph_for_each_fact()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, water);

        var (_, returned) = await DivideFromSomethingElse(browser, water, every: true);

        Assert.Contains("Saved: Made Up 1 is divided over 1 part.</p>", returned);
        Assert.Matches(@"<p>Every bill from [^<]* is divided in this way\.</p>", returned);
    }

    [Fact]
    public async Task Of_four_divided_bills_only_the_last_one_is_announced()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        var parties = Enumerable.Range(1, 4).ToList();
        await Import(browser, [.. parties.Select(party => Row($"W{party}", "01-11-2026", "20,00", party))]);
        foreach (var party in parties)
            Propose(party, 95, water);

        var returned = await Read(await browser.GetAsync(Page));
        foreach (var party in parties)
            (_, returned) = await DivideFromSomethingElse(browser, water, listed: returned);

        Assert.Equal(4, Regex.Matches(returned, "✓</span> Saved: Made Up \\d is divided").Count);
        Assert.Single(Regex.Matches(returned, "role=\"status\""));
    }

    [Fact]
    public async Task Dividing_one_of_several_bills_keeps_the_proposal_for_the_others()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-10-2026", "20,00", 1), Row("W2", "01-11-2026", "20,00", 1));
        Propose(1, 95, water);

        var (_, returned) = await DivideFromSomethingElse(browser, water);
        var saved = await Answer(browser, Ask(returned, "Made Up 1"), "yes");

        Assert.Contains("✓</span> Saved: Made Up 1 is divided over 1 part.</p>", returned);
        Assert.DoesNotContain("Nothing is left to answer here.", returned);
        Assert.Contains("Made Up 1</bdi>: Wonen · Water", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_question_that_was_answered_meanwhile_goes_back_to_the_list_and_other_addresses_do_not()
    {
        var browser = await SignedIn();
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));

        var gone = await browser.GetAsync($"{QuestionsPage}?vraag=999&terug=%2Ftransacties%2Fvoorstellen%3Fbezoek%3Da");
        var outside = await Read(await browser.GetAsync($"{QuestionsPage}?vraag=999&terug=https%3A%2F%2Fexample.org"));

        Assert.Equal($"{Page}?bezoek=a", gone.Headers.Location!.OriginalString);
        Assert.DoesNotContain("example.org", outside);
    }

    [Fact]
    public async Task Outside_the_budget_says_so_and_one_payment_makes_no_rule_but_more_of_them_do()
    {
        var browser = await SignedIn();
        await Import(browser, Row("A1", "01-11-2026", "245,00", 1), Row("B1", "01-10-2026", "10,00", 2),
            Row("B2", "01-11-2026", "12,00", 2));
        Propose(1, 90, reason: "A made-up trip");
        Propose(2, 90, reason: "");

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Contains("Not in the budget", listed);
        Assert.Contains("1 November 2026", listed);
        Assert.Contains("<span class=\"when\">2 payments</span>", listed);
        Assert.Matches("<h3>Why</h3>\\s*<p>90% sure. A made-up trip</p>", listed);
        Assert.Contains("Qwen gives no reason.", listed);
        Assert.Contains("<li>1 October 2026 · <span class=\"n\">-€ 10,00</span> Term<div class=\"behind bank\">", listed);

        var one = await Answer(browser, Ask(listed, "Made Up 1"), "yes");
        Assert.Empty(Rules);

        await Answer(browser, Ask(one, "Made Up 2"), "yes");
        Assert.Equal(new RuleTarget.Outside("Proposed by Qwen"), Assert.Single(Rules).Target);
        Assert.Empty(Store.Unplaced());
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

        Assert.Contains("-€ 10,00</span> Vakantie<div class=\"behind bank\">", listed);
        Assert.Contains("-€ 12,00</span> Cadeau<div class=\"behind bank\">", listed);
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
    public async Task A_proposal_for_a_line_that_was_stopped_is_not_saved()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var listed = await Read(await browser.GetAsync(Page));

        Budget.StopLine(line, new DateOnly(2026, 12, 1), User);
        var after = await Answer(browser, Ask(listed, "Made Up 1"), "yes");

        Assert.Contains("Made Up 1</bdi>: not proposed any more. Nothing is changed.", after);
        Assert.Single(Store.Unplaced());
        Assert.Empty(Rules);
    }

    [Fact]
    public async Task The_second_person_to_answer_sees_that_it_was_done_and_nothing_is_placed_twice()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(first, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var mine = Ask(await Read(await first.GetAsync(Page)), "Made Up 1");
        var theirs = Ask(await Read(await second.GetAsync(Page)), "Made Up 1");

        await Answer(first, mine, "yes");
        var page = await Answer(second, theirs, "yes");
        await Answer(first, mine, "yes");

        Assert.Contains("answered already. Nothing is changed.", page);
        Assert.Single(Assert.Single(Store.Payments()).Parts);
        Assert.Single(Rules);
    }

    [Fact]
    public async Task A_proposal_that_changed_after_the_page_was_opened_is_refused_and_shown_as_it_is_now()
    {
        var browser = await SignedIn();
        await Import(browser, Row("A1", "01-11-2026", "245,00", 1));
        Propose(1, 90, reason: "A made-up trip");
        var listed = await Read(await browser.GetAsync(Page));

        Propose(1, 90, reason: "A made-up gift");
        var refused = await Answer(browser, Ask(listed, "Made Up 1"), "yes");

        Assert.Contains("Nothing is saved: this proposal changed. Look at it again.", refused);
        Assert.Contains("A made-up gift", refused);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Yes_is_refused_when_the_import_added_a_payment_to_the_proposal_after_the_page_was_opened()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var listed = await Read(await browser.GetAsync(Page));

        await Import(browser, Row("W2", "01-12-2026", "20,00", 1));
        var refused = await Answer(browser, Ask(listed, "Made Up 1"), "yes");

        Assert.Contains("Nothing is saved: this proposal changed. Look at it again.", refused);
        Assert.Contains("2 payments", refused);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Empty(Rules);
    }

    [Fact]
    public async Task Undo_brings_back_the_proposal_that_was_on_the_screen_when_something_else_was_chosen()
    {
        var browser = await SignedIn();
        var power = AddLine("Power", 360m);
        await Import(browser, Row("A1", "01-11-2026", "245,00", 1));
        Propose(1, 90, reason: "A made-up trip");
        var visit = Ask(await Read(await browser.GetAsync(Page)), "Made Up 1").Visit;

        Propose(1, 90, reason: "A made-up gift");
        var listed = await Read(await browser.GetAsync($"{Page}?bezoek={visit}"));
        var link = Else().Match(listed).Groups["href"].Value;
        var back = Back().Match(await Read(await browser.GetAsync(link))).Groups["value"].Value;
        var returned = await Read(await Follow(browser, await TemporaryHost.Submit(browser, link, QuestionsPage,
            ("ids", $"{IdOf("A1")}"), ("Lines", $"{power}"), ("terug", back))));
        var undone = await Undo(browser, returned, "Made Up 1");

        Assert.Contains("A made-up gift", undone);
        Assert.DoesNotContain("A made-up trip", undone);
    }

    [Fact]
    public async Task Save_after_somebody_else_answered_the_question_goes_back_to_the_list()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var water = AddLine("Water", 240m);
        var power = AddLine("Power", 360m);
        await Import(first, Row("W1", "01-11-2026", "20,00", 1), Row("X1", "01-11-2026", "30,00", 2));
        Propose(1, 95, water);
        var listed = await Read(await first.GetAsync(Page));
        var id = IdOf("W1");
        var link = Else().Match(listed).Groups["href"].Value;
        var back = Back().Match(await Read(await first.GetAsync(link))).Groups["value"].Value;

        await Answer(second, Ask(await Read(await second.GetAsync(Page)), "Made Up 1"), "yes");
        var response = await TemporaryHost.Submit(first, QuestionsPage, QuestionsPage,
            ("ids", $"{id}"), ("Lines", $"{power}"), ("terug", back));

        Assert.StartsWith($"{Page}?bezoek=", response.Headers.Location!.OriginalString);
        Assert.Contains("Made Up 1</bdi>: answered already. Nothing is changed.",
            await Read(await Follow(first, response)));
        Assert.Equal(water, Assert.Single(Store.Payments().SelectMany(payment => payment.Parts)).LineId);
    }

    [Fact]
    public async Task Undo_is_refused_when_somebody_changed_the_payment_after_the_answer()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, line);
        var saved = await Answer(browser, Ask(await Read(await browser.GetAsync(Page)), "Made Up 1"), "yes");

        var payment = Assert.Single(Store.Payments());
        Store.Correct(payment, new Placement.Outside("gift"), null, User);
        var refused = await Undo(browser, saved, "Made Up 1");

        Assert.Contains("Not undone: somebody changed a payment of this answer after it. Nothing is changed.", refused);
        Assert.Equal("gift", Assert.Single(Assert.Single(Store.Payments()).Parts).Reason);
    }

    [Fact]
    public async Task Undo_of_something_else_is_refused_when_somebody_changed_the_payment_after_the_answer()
    {
        var browser = await SignedIn();
        var water = AddLine("Water", 240m);
        var power = AddLine("Power", 360m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", 1));
        Propose(1, 95, water);
        var link = Else().Match(await Read(await browser.GetAsync(Page))).Groups["href"].Value;
        var back = Back().Match(await Read(await browser.GetAsync(link))).Groups["value"].Value;
        var returned = await Read(await Follow(browser, await TemporaryHost.Submit(browser, link, QuestionsPage,
            ("ids", $"{IdOf("W1")}"), ("Lines", $"{power}"), ("terug", back))));

        var payment = Assert.Single(Store.Payments());
        Store.Correct(payment, new Placement.Outside("gift"), null, User);
        var refused = await Undo(browser, returned, "Made Up 1");

        Assert.Contains("Not undone: somebody changed a payment of this answer after it. Nothing is changed.", refused);
        Assert.Equal("gift", Assert.Single(Assert.Single(Store.Payments()).Parts).Reason);
    }

    [Fact]
    public async Task An_answer_from_a_page_that_is_gone_says_so()
    {
        var browser = await SignedIn();

        var response = await TemporaryHost.Submit(browser, QuestionsPage, $"{Page}?handler=Answer",
            ("visit", "gone"), ("item", "a"), ("answer", "yes"));

        Assert.Contains("This page is old, so nothing is changed.", await Read(await Follow(browser, response)));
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
    public async Task After_an_import_a_question_with_a_suggestion_is_not_counted_as_a_proposal_too()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 240m);
        await Import(browser, Row("W1", "01-10-2026", "20,00", 1), Row("W2", "02-10-2026", "20,00", 1));
        foreach (var payment in Store.Unplaced())
            Store.Place(payment.Id, new Placement.OnLines([(line, payment.Transaction.Amount)]), new PlacedBy.Person(User));
        Propose(Key(1), 95, "made up", line);

        var imported = await Read(await TemporaryHost.Upload(browser, ImportPage,
            string.Join('\n', Header, Row("W3", "01-11-2026", "20,00", 1))));

        Assert.Contains("Proposals to approve: 0", imported);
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
        Assert.Contains("Proposals <b>1</b></a>", ready);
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
        for (var attempt = 0; attempt < 12_000 && worker.State is not ModelState.Away; attempt++)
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

    private async Task<(HttpResponseMessage Redirected, string Returned)> DivideFromSomethingElse(
        HttpClient browser, long line, bool every = false, string? listed = null)
    {
        var link = Else().Match(listed ?? await Read(await browser.GetAsync(Page))).Groups["href"].Value;
        var question = await Read(await browser.GetAsync(link));
        var parts = Regex.Match(question, "href=\"(?<href>[^\"]+)\">There is more in this bill</a>").Groups["href"].Value;
        var opened = await Read(await browser.GetAsync(parts));
        var back = Regex.Match(opened, "name=\"terug\" value=\"(?<value>[^\"]*)\"").Groups["value"].Value;

        var response = await TemporaryHost.Submit(browser, parts, parts,
            [("seen", ""), ("do", "save"), ("terug", back), ("Lines", $"{line}"), ($"Amounts[{line}]", "20,00"),
                .. every ? new[] { ("Every", "true") } : []]);
        var redirected = await browser.GetAsync(response.Headers.Location);
        return (redirected, await Read(await Follow(browser, redirected)));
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

    private sealed record Proposed(string Label, string Visit, string Item, string Stamp);

    private static List<Proposed> Asks(string page) => Forms().Matches(page)
        .Select(form => new Proposed(form.Groups["label"].Value, Field(form.Groups["body"].Value, "visit"),
            Field(form.Groups["body"].Value, "item"), Field(form.Groups["body"].Value, "stamp")))
        .ToList();

    private static Proposed Ask(string page, string who) =>
        Assert.Single(Asks(page), ask => ask.Label.StartsWith(who, StringComparison.Ordinal));

    private static string Field(string form, string name) =>
        Regex.Match(form, $"name=\"{name}\" value=\"(?<value>[^\"]*)\"").Groups["value"].Value;

    private static Task<string> Answer(HttpClient browser, Proposed ask, string answer) => Post(browser, "Answer",
        ("visit", ask.Visit), ("item", ask.Item), ("stamp", ask.Stamp), ("answer", answer));

    private static Task<string> Undo(HttpClient browser, string page, string who)
    {
        var form = Assert.Single(UndoForms().Matches(page).Select(match => match.Value),
            body => body.Contains($"aria-label=\"Undo {who}:", StringComparison.Ordinal));

        return Post(browser, "Undo", ("visit", Field(form, "visit")), ("answer", Field(form, "answer")));
    }

    private static async Task<string> Post(HttpClient browser, string handler, params (string, string)[] fields) =>
        await Read(await Follow(browser,
            await TemporaryHost.Submit(browser, QuestionsPage, $"{Page}?handler={handler}", fields)));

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

    [GeneratedRegex("<form class=\"yn\"[^>]*aria-label=\"(?<label>[^\"]*)\"[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline)]
    private static partial Regex Forms();

    [GeneratedRegex("<form method=\"post\"[^>]*>.*?</form>", RegexOptions.Singleline)]
    private static partial Regex UndoForms();

    [GeneratedRegex("<a class=\"button plain\" href=\"(?<href>[^\"]*)\"[^>]*>Something else</a>")]
    private static partial Regex Else();

    [GeneratedRegex("name=\"terug\" value=\"(?<value>[^\"]*)\"")]
    private static partial Regex Back();
}
