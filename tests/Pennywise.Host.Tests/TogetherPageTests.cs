using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class TogetherPageTests : IDisposable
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
    public async Task Five_groups_with_one_tick_off_settle_four_and_leave_the_fifth_as_questions()
    {
        var browser = await SignedIn();
        var rows = Enumerable.Range(1, 5).SelectMany(group => new[]
        {
            Out($"0{group}-03-2026", $"{group * 100},00", group * 2, $"Tickets {group}"),
            In($"0{group}-03-2026", $"{group * 100 - 1},50", group * 2 + 1, $"Friend {group}"),
        }).ToArray();

        var imported = await Import(browser, rows);

        Assert.Contains("First your own accounts, then what belongs together, then the rest", imported);
        Assert.Contains("href=\"/transacties/samen\">Belongs together: 5</a>", imported);
        Assert.Contains("Other questions: 0", imported);
        Assert.Contains("5 groups of payments belong together", await Read(await browser.GetAsync(QuestionsPage)));

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Contains("Tickets 1 € 100,00, paid back by Friend 1 € 99,50 on the same day", listed);
        Assert.Contains("€ 0,50 stays with Household", listed);
        Assert.Contains("<td class=\"n\">Paid back</td>", listed);
        Assert.Contains("These belong together", listed);
        var shown = Values(listed);
        Assert.Equal(5, shown.Count);
        Assert.Contains("5 groups, 10 payments in this list.", listed);
        Assert.Equal(10, Store.Unplaced().Count);

        var saved = await Press(browser, shown, shown.Skip(1).ToList());

        Assert.Contains("Saved: 4 groups settled, 8 payments placed.", saved);
        Assert.Contains("1 group without a tick: its open payments are questions.", saved);
        Assert.Contains("There is nothing to put together.", saved);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Contains("Questions (2)</a>", saved);

        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        var undone = await Follow(browser, await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Undo", ("key", key)));

        Assert.Contains("Undone: the payments are as they were.", undone);
        Assert.Equal(10, Store.Unplaced().Count);
        Assert.Equal(5, Values(undone).Count);
    }

    [Fact]
    public async Task A_list_that_changed_saves_nothing()
    {
        var browser = await SignedIn();
        await Import(browser, Out("01-03-2026", "100,00", 1, "Tickets"), In("01-03-2026", "100,00", 2, "Kim"));
        var shown = Values(await Read(await browser.GetAsync(Page)));
        Store.Place(Store.Unplaced()[0].Id, new Placement.Outside("gift"), new PlacedBy.Person(User));

        var refused = await Press(browser, shown, shown);

        Assert.Contains("This list is not the same any more. Nothing is saved.", refused);
        Assert.Single(Store.Unplaced());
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
        var listed = await Read(await browser.GetAsync(Page));
        Assert.Contains("paid back by Kim € 50,00 19 days apart", listed);
        Assert.Contains("A part of € 120,00 came back", listed);
        await Press(browser, Values(listed), Values(listed));

        Assert.Contains("€ 70<small>,00</small>", await Read(await browser.GetAsync("/")));

        await Import(browser, In("25-03-2026", "70,00", 2, "Kim"));
        var rest = Values(await Read(await browser.GetAsync(Page)));
        await Press(browser, rest, rest);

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
        Assert.Contains("From the bills account", listed);
        Assert.Contains("These are ordinary bills. The transfer is placed, and the bill still gets its budget line.", listed);
        Assert.Contains("Insurer € 800,00, paid with money from Bills € 800,00 on the same day", listed);
        Assert.DoesNotContain("name=\"ticked\"", listed);
        Assert.Single(Store.Unplaced());
        var question = await Read(await browser.GetAsync(QuestionsPage));
        Assert.Contains("Fits best", question);
        Assert.Contains("Home · same amount", question);
    }

    [Fact]
    public async Task Money_from_savings_is_proposed_from_that_account()
    {
        var browser = await SignedIn();
        Store.AddAccount(Savings, "Holiday", AccountKind.Pot, "joint");
        await Import(browser, Out("01-03-2026", "640,00", 1, "Holiday park"),
            Row("01-03-2026", "Bijschrijvingen", "640,00", Savings, "Household"));

        var listed = await Read(await browser.GetAsync(Page));

        Assert.Contains("Holiday park € 640,00, paid with money from Holiday € 640,00 on the same day", listed);
        Assert.Contains("<td class=\"n\">From Holiday</td>", listed);
        await Press(browser, Values(listed), Values(listed));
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

        var listed = await browser.GetStringAsync(Page);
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

    private static List<string> Values(string page) => Ticked().Matches(page)
        .Select(match => match.Groups["value"].Value)
        .ToList();

    private static async Task<string> Press(HttpClient browser, List<string> shown, List<string> ticked) =>
        await Follow(browser, await TemporaryHost.Submit(browser, ImportPage, Page,
            [.. shown.Select(value => ("shown", value)), .. ticked.Select(value => ("ticked", value))]));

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

    [GeneratedRegex("name=\"ticked\" value=\"(?<value>[^\"]+)\"")]
    private static partial Regex Ticked();
}
