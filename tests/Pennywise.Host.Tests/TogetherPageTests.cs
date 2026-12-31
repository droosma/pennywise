using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class TogetherPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/samen";
    private const string QuestionsPage = "/transacties/vragen";
    private const string ImportPage = "/transacties/inlezen";
    private const string Joint = "NL00TEST0123456789";
    private const string Bills = "NL00TEST0000000099";
    private const string Savings = "1000001";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private int _references;

    public TogetherPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private SettlementStore Settlement => _host.Services.GetRequiredService<SettlementStore>();

    [Fact]
    public async Task Nothing_is_chosen_and_nothing_changes_when_the_page_is_only_opened()
    {
        var browser = await SignedIn();
        var imported = await Import(browser, Pairs(5));

        Assert.Contains("First your own accounts, then what belongs together, then the rest", imported);
        Assert.Contains("href=\"/transacties/samen\">Belongs together: 5</a>", imported);
        Assert.Contains("Other questions: 0", imported);
        Assert.Contains("5 groups of payments belong together", await Read(await browser.GetAsync(QuestionsPage)));

        var listed = await Get(browser);
        var text = WebUtility.HtmlDecode(listed);

        Assert.Contains("<h1>Do these belong together?</h1>", text);
        Assert.Contains("5 questions. Every answer is saved at once.", text);
        Assert.Contains("<h2>Paid back</h2>", text);
        Assert.Contains("Yes: both stay out of the budget.", text);
        Assert.Contains("€ 0,50 stays with Household", text);
        Assert.Contains("<span class=\"n\">− € 100<small>,00</small></span>", text);
        Assert.Contains("<span class=\"n\">+ € 99<small>,50</small></span>", text);
        Assert.Equal(5, TogetherForms.Asks(listed).Count);
        Assert.Equal("Tickets 1 € 100,00, paid back by Friend 1 € 99,50 on the same day",
            TogetherForms.Asks(listed)[0].Label);
        Assert.DoesNotContain("type=\"checkbox\"", listed);
        Assert.DoesNotContain("savebar", listed);
        Assert.Equal(10, Store.Unplaced().Count);
        Assert.Empty(Settlement.Declined());
    }

    [Fact]
    public async Task Each_payment_is_on_the_page_once()
    {
        var browser = await SignedIn();
        await Import(browser, Pairs(3));

        var listed = WebUtility.HtmlDecode(await Get(browser));
        var rows = Regex.Matches(listed, "<div class=\"r\"><span class=\"name\"><bdi>(?<name>[^<]+)</bdi>")
            .Select(row => row.Groups["name"].Value);

        Assert.Equal(["Tickets 1", "Friend 1", "Tickets 2", "Friend 2", "Tickets 3", "Friend 3"], rows);
        Assert.Equal(3, Regex.Matches(listed, "<summary>What the bank says</summary>").Count);
    }

    [Fact]
    public async Task Yes_settles_only_that_group_and_no_makes_only_its_payments_questions()
    {
        var browser = await SignedIn();
        await Import(browser, Pairs(3));
        var listed = await Get(browser);

        var yes = await TogetherForms.Yes(browser, TogetherForms.Ask(listed, "Tickets 2 "));

        Assert.Contains("<bdi>Tickets 2 and Friend 2</bdi>: paid back</p>", yes);
        Assert.Equal(2, TogetherForms.Asks(yes).Count);
        Assert.Equal(4, Store.Unplaced().Count);
        Assert.Empty(Settlement.Declined());

        var no = await TogetherForms.No(browser, TogetherForms.Ask(yes, "Tickets 1 "));

        Assert.Contains("<bdi>Tickets 1 and Friend 1</bdi>: back to the questions</p>", no);
        Assert.Contains("<bdi>Tickets 2 and Friend 2</bdi>: paid back</p>", no);
        Assert.Equal(4, Store.Unplaced().Count);
        Assert.Single(Settlement.Declined());
        Assert.Contains("Questions (2)</a>", no);
        var again = await Get(browser);
        Assert.Equal("Tickets 3 ", Assert.Single(TogetherForms.Asks(again)).Label[..10]);
        Assert.DoesNotContain("Tickets 2", again);
    }

    [Fact]
    public async Task The_page_comes_back_with_the_focus_on_the_next_question()
    {
        var browser = await SignedIn();
        await Import(browser, Pairs(3));
        var second = TogetherForms.Ask(await Get(browser), "Tickets 2 ");

        var response = await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Answer",
            ("visit", second.Visit), ("item", second.Item), ("answer", "yes"));

        Assert.Equal($"{Page}?bezoek={second.Visit}#q2", response.Headers.Location!.ToString());
        Assert.Contains("<li class=\"pair\" id=\"q2\" tabindex=\"-1\">", await browser.GetStringAsync(response.Headers.Location));
    }

    [Fact]
    public async Task Undo_of_a_yes_and_of_a_no_works_after_other_answers()
    {
        var browser = await SignedIn();
        await Import(browser, Pairs(3));
        var page = await Get(browser);
        var third = TogetherForms.Ask(page, "Tickets 3 ");
        page = await TogetherForms.Yes(browser, TogetherForms.Ask(page, "Tickets 1 "));
        page = await TogetherForms.No(browser, TogetherForms.Ask(page, "Tickets 2 "));
        page = await TogetherForms.Yes(browser, third);

        page = await TogetherForms.Undo(browser, page, "Tickets 1 and Friend 1");

        Assert.Equal(4, Store.Unplaced().Count);
        Assert.Single(Settlement.Declined());
        Assert.StartsWith("Tickets 1 ", Assert.Single(TogetherForms.Asks(page)).Label);

        page = await TogetherForms.Undo(browser, page, "Tickets 2 and Friend 2");

        Assert.Empty(Settlement.Declined());
        Assert.Equal(2, TogetherForms.Asks(page).Count);
        Assert.Contains("<bdi>Tickets 3 and Friend 3</bdi>: paid back</p>", page);
    }

    [Theory]
    [InlineData("yes", "yes")]
    [InlineData("yes", "no")]
    [InlineData("no", "yes")]
    public async Task A_group_that_was_answered_in_another_window_says_so_and_changes_nothing(string first, string then)
    {
        var browser = await SignedIn();
        await Import(browser, Pairs(1));
        var one = Assert.Single(TogetherForms.Asks(await Get(browser)));
        var other = Assert.Single(TogetherForms.Asks(await Get(browser)));
        await (first == "yes" ? TogetherForms.Yes(browser, one) : TogetherForms.No(browser, one));
        var (unplaced, declined) = (Store.Unplaced().Count, Settlement.Declined().Count);

        var late = await (then == "yes" ? TogetherForms.Yes(browser, other) : TogetherForms.No(browser, other));

        Assert.Contains("<bdi>Tickets 1 and Friend 1</bdi>: answered already. Nothing is changed.", late);
        Assert.Equal(unplaced, Store.Unplaced().Count);
        Assert.Equal(declined, Settlement.Declined().Count);
    }

    [Fact]
    public async Task An_answer_on_a_page_that_is_forgotten_changes_nothing()
    {
        var browser = await SignedIn();
        await Import(browser, Pairs(1));
        var ask = Assert.Single(TogetherForms.Asks(await Get(browser)));

        var refused = await TogetherForms.Yes(browser, ask with { Visit = "gone" });

        Assert.Contains("This page is old. Nothing is changed. Try again.", refused);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task An_answer_that_the_store_refuses_is_shown_at_its_group()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "120,00", 1, "Concert tickets"));
        Settlement.PaidFor(IdOf("Concert tickets"), "Kim", User);
        await Import(browser, In("05-03-2026", "120,00", 2, "Kim"));
        var ask = Assert.Single(TogetherForms.Asks(await Get(browser)));
        await Import(browser, In("09-03-2026", "120,00", 2, "Kim"));
        var advance = Assert.Single(Settlement.Open());
        var later = Store.Unplaced().MaxBy(payment => payment.Transaction.Date)!;
        Settlement.Settle([new Together(new StoredTransaction(advance.PaymentId, later.AccountId, later.Transaction),
            [new StoredTransaction(later.Id, later.AccountId, later.Transaction)], PaidWith.PaidBack, null, 0m, "Kim")], User);

        var refused = WebUtility.HtmlDecode(await TogetherForms.Yes(browser, ask));

        Assert.Contains("<p role=\"alert\"><strong>Nothing is settled: this advance has come back already.", refused);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Two_repayments_of_one_payment_show_that_payment_once()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "120,00", 1, "Concert tickets"));
        Settlement.PaidFor(IdOf("Concert tickets"), "Kim", User);
        await Import(browser, In("05-03-2026", "50,00", 2, "Kim"), In("09-03-2026", "70,00", 2, "Kim"));

        var listed = await Get(browser);

        Assert.Single(Regex.Matches(listed, "<bdi>Concert tickets</bdi></span>"));
        Assert.Contains("Also for <bdi>Concert tickets</bdi> above", listed);
        Assert.Equal(2, TogetherForms.Asks(listed).Count);
    }

    [Fact]
    public async Task An_advance_is_on_the_overview_until_its_repayment_is_approved()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "120,00", 1, "Concert tickets"));
        Assert.DoesNotContain("Still to come back", await Read(await browser.GetAsync("/")));
        var id = Assert.Single(Store.Unplaced()).Id;

        var asked = await Read(await browser.GetAsync(QuestionsPage));
        Assert.Contains("Paid for somebody", asked);

        var saved = await Answer(browser, ("ids", $"{id}"), ("Other", "for"), ("PersonName", "Kim"));

        Assert.Contains("Still to come back from Kim: € 120,00.", saved);
        Assert.Contains("outside the budget", saved);
        Assert.Empty(Store.Unplaced());
        var overview = await Read(await browser.GetAsync("/"));
        Assert.Contains("Still to come back", overview);
        Assert.Contains("Concert tickets</a>", overview);
        Assert.Contains("<bdi>Kim</bdi> · since 1 March 2026", overview);
        Assert.Contains("€ 120<small>,00</small>", overview);

        await Import(browser, In("20-03-2026", "50,00", 2, "Kim"));
        var page = await Get(browser);
        var listed = WebUtility.HtmlDecode(page);
        Assert.Contains("paid back by Kim € 50,00 19 days apart", listed);
        Assert.Contains("A part of € 120,00 came back", listed);
        await TogetherForms.Yes(browser, Assert.Single(TogetherForms.Asks(page)));

        Assert.Contains("€ 70<small>,00</small>", await Read(await browser.GetAsync("/")));

        await Import(browser, In("25-03-2026", "70,00", 2, "Kim"));
        await TogetherForms.YesToAll(browser);

        Assert.DoesNotContain("Still to come back", await Read(await browser.GetAsync("/")));
    }

    [Fact]
    public async Task Undo_of_paid_for_somebody_makes_the_payment_a_question_again()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "120,00", 1, "Concert tickets"));
        var saved = await Answer(browser, ("ids", $"{Store.Unplaced()[0].Id}"), ("Other", "for"), ("PersonName", "Kim"));
        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;

        await TemporaryHost.Submit(browser, ImportPage, $"{QuestionsPage}?handler=Undo", ("key", key));

        Assert.Single(Store.Unplaced());
        Assert.Empty(Settlement.Open());
    }

    [Theory]
    [InlineData("", "", "Choose or type who this was for.")]
    [InlineData("Kim", "gift", "You filled in more than one kind of payment.")]
    public async Task Paid_for_somebody_says_what_is_wrong_and_saves_nothing(string person, string reason, string message)
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "120,00", 1, "Concert tickets"));

        var refused = await Answer(browser, ("ids", $"{Store.Unplaced()[0].Id}"), ("Other", "for"),
            ("PersonName", person), ("Reason", reason));

        Assert.Contains(message, refused);
        Assert.Contains("Not saved", refused);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Money_that_came_in_can_pay_back_an_open_advance_or_a_payment_near_it()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "80,00", 1, "Dinner"), Out("02-03-2026", "45,00", 3, "Parking"),
            In("03-03-2026", "45,00", 4, "Somebody"), In("20-03-2026", "90,00", 2, "Noor"));
        var dinner = IdOf("Dinner");
        Settlement.PaidFor(dinner, "Kim", User);
        var advance = Assert.Single(Settlement.Open()).Id;
        var parking = IdOf("Parking");
        var noor = IdOf("Noor");

        var asked = await Read(await browser.GetAsync($"{QuestionsPage}?vraag={noor}"));
        Assert.Contains("Kim: Dinner, 1 March 2026, € 80,00 still to come back", asked);

        var tooMuch = await Answer(browser, ("ids", $"{noor}"), ("Other", "Paid back to us"), ("Back", $"a{advance}"));
        Assert.Contains("more came back than is still open", tooMuch);

        var near = await Read(await browser.GetAsync($"{QuestionsPage}?vraag={IdOf("Somebody")}"));
        Assert.Contains($"value=\"p{parking}\"", near);
        var gone = await Answer(browser, ("ids", $"{IdOf("Somebody")}"), ("Other", "Paid back to us"), ("Back", "p999"));
        Assert.Contains("That is not open any more.", gone);

        var saved = await Answer(browser, ("ids", $"{IdOf("Somebody")}"), ("Other", "Paid back to us"), ("Back", $"p{parking}"));

        Assert.Contains("Also settled: Parking, -€ 45,00.", saved);
        Assert.Equal([noor], Store.Unplaced().Select(payment => payment.Id));
    }

    [Fact]
    public async Task An_open_advance_chosen_in_a_question_is_paid_back_and_undo_opens_it_again()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "80,00", 1, "Dinner"), In("20-03-2026", "50,00", 2, "Noor"));
        Settlement.PaidFor(IdOf("Dinner"), "Kim", User);
        var advance = Assert.Single(Settlement.Open()).Id;
        var noor = IdOf("Noor");

        var saved = await Answer(browser, ("ids", $"{noor}"), ("Other", "Paid back to us"), ("Back", $"a{advance}"),
            ("Always", "true"));

        Assert.Contains("Paid back by Kim: Dinner.", saved);
        Assert.Contains("No rule is made for this kind of answer.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Equal(50m, Assert.Single(Settlement.Open()).Back);

        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        await TemporaryHost.Submit(browser, ImportPage, $"{QuestionsPage}?handler=Undo", ("key", key));

        Assert.Equal([noor], Store.Unplaced().Select(payment => payment.Id));
        Assert.Equal(0m, Assert.Single(Settlement.Open()).Back);
    }

    [Theory]
    [InlineData("", "Sam")]
    [InlineData("Kim", "Kim")]
    public async Task A_typed_name_goes_before_the_chosen_person(string typed, string expected)
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "120,00", 1, "Concert tickets"));

        var saved = await Answer(browser, ("ids", $"{Store.Unplaced()[0].Id}"), ("Other", "for"),
            ("Person", "Sam"), ("PersonName", typed));

        Assert.Contains($"Still to come back from {expected}: € 120,00.", saved);
        Assert.Equal(expected, Assert.Single(Settlement.Open()).For);
    }

    [Fact]
    public async Task A_bill_paid_from_the_bills_account_stays_a_question_with_its_line_as_best_fit()
    {
        var browser = await SignedIn();
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        Budget.AddLine(new NewLine("joint", "Home", "Insurance", null, LineKind.Bill,
            new AmountVersion(800m, Rhythm.Yearly, null)), User);

        var imported = await Import(browser, Out("01-03-2026", "800,00", 1, "Insurer"),
            Row("01-03-2026", "Bijschrijvingen", "800,00", Bills, "Household"));

        Assert.DoesNotContain("Belongs together", imported);
        var listed = await Read(await browser.GetAsync(Page));
        Assert.Contains("<details class=\"quiet\">", listed);
        Assert.Contains("<summary>1 bill was paid with money from Bills. Nothing to answer.</summary>", listed);
        Assert.Single(Regex.Matches(listed, "<bdi>Insurer</bdi></span>"));
        Assert.DoesNotContain("name=\"answer\"", listed);
        Assert.Single(Store.Unplaced());
        var question = await Read(await browser.GetAsync(QuestionsPage));
        Assert.Contains("Fits best", question);
        Assert.Contains("Home · same amount", question);
    }

    [Fact]
    public async Task A_bill_that_still_needs_its_transfer_placed_is_asked_under_its_own_heading()
    {
        var browser = await SignedIn();
        Budget.AddLine(new NewLine("joint", "Home", "Insurance", null, LineKind.Bill,
            new AmountVersion(800m, Rhythm.Yearly, null)), User);
        await Import(browser, Out("01-03-2026", "800,00", 1, "Insurer"),
            Row("01-03-2026", "Bijschrijvingen", "800,00", Bills, "Household"));
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");

        var listed = await Get(browser);

        Assert.Contains("<h2>Paid with money from Bills</h2>", listed);
        Assert.Contains("Yes: the transfer is placed, and the bill still gets its budget line.", listed);

        var saved = await TogetherForms.Yes(browser, Assert.Single(TogetherForms.Asks(listed)));

        Assert.Contains(": paid with money from Bills</p>", saved);
        Assert.Equal("Insurer", Assert.Single(Store.Unplaced()).Transaction.CounterName);
    }

    [Fact]
    public async Task Money_from_savings_is_proposed_from_that_account()
    {
        var browser = await SignedIn();
        Store.AddAccount(Savings, "Holiday", AccountKind.Pot, "joint");
        await Import(browser, Out("01-03-2026", "640,00", 1, "Holiday park"),
            Row("01-03-2026", "Bijschrijvingen", "640,00", Savings, "Household"));

        var listed = await Get(browser);

        Assert.Contains("<h2>Paid from your savings</h2>", listed);
        var ask = Assert.Single(TogetherForms.Asks(listed));
        Assert.Equal("Holiday park € 640,00, paid with money from Holiday € 640,00 on the same day", ask.Label);
        Assert.Contains(": paid from Holiday</p>", await TogetherForms.Yes(browser, ask));
        Assert.Empty(Store.Unplaced());
        Assert.Contains(Store.Payments().SelectMany(payment => payment.Parts), part => part.Reason == "Paid from Holiday");
    }

    [Fact]
    public async Task Names_with_HTML_are_shown_as_text()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "100,00", 1, "<b>Tickets</b>"), In("01-03-2026", "100,00", 2, "<i>Kim</i>"),
            Out("05-03-2026", "300,00", 3, "<u>Trip</u>"));
        Settlement.PaidFor(IdOf("<u>Trip</u>"), "<s>Noor</s>", User);

        var listed = await Get(browser);
        var overview = await browser.GetStringAsync("/");

        Assert.Contains("&lt;b&gt;Tickets&lt;/b&gt;", listed);
        Assert.Contains("&lt;i&gt;Kim&lt;/i&gt;", listed);
        Assert.DoesNotContain("<i>Kim", listed);
        Assert.Contains("&lt;u&gt;Trip&lt;/u&gt;", overview);
        Assert.Contains("&lt;s&gt;Noor&lt;/s&gt;", overview);
        Assert.DoesNotContain("<s>Noor", overview);
    }

    private long IdOf(string name) => Store.Unplaced().Single(row => row.Transaction.CounterName == name).Id;

    private string Row(string date, string direction, string amount, string counter, string name) =>
        $"{Joint};{date};EUR;{direction};{amount};{counter};{name};Online bankieren;{name};;;R{++_references}";

    private string Out(string date, string amount, int party, string name) =>
        Row(date, "Afschrijvingen", amount, $"NL00TEST{party:0000000000}", name);

    private string In(string date, string amount, int party, string name) =>
        Row(date, "Bijschrijvingen", amount, $"NL00TEST{party:0000000000}", name);

    private async Task<string> Import(HttpClient browser, params string[] rows)
    {
        if (Store.Accounts().All(account => account.Number != Joint))
            Store.AddAccount(Joint, "Household", AccountKind.Joint, "joint");

        return await Read(await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows])));
    }

    private static async Task<string> Get(HttpClient browser) =>
        (await browser.GetStringAsync(Page)).ReplaceLineEndings("\n");

    private string[] Pairs(int count) => Enumerable.Range(1, count).SelectMany(group => new[]
    {
        Out($"0{group}-03-2026", $"{group * 100},00", group * 2, $"Tickets {group}"),
        In($"0{group}-03-2026", $"{group * 100 - 1},50", group * 2 + 1, $"Friend {group}"),
    }).ToArray();

    private static async Task<string> Answer(HttpClient browser, params (string, string)[] fields) =>
        await Follow(browser, await TemporaryHost.Submit(browser, ImportPage, QuestionsPage, fields));

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response) =>
        await Read(response.StatusCode == HttpStatusCode.Redirect
            ? await browser.GetAsync(response.Headers.Location)
            : response);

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
}
