using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

[CollectionDefinition(nameof(QuestionListPageTests), DisableParallelization = true)]
[Collection(nameof(QuestionListPageTests))]
public sealed partial class QuestionListPageTests : IDisposable
{
    private const string FakeUser = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";
    private const string Page = "/transacties/vragen/lijst";
    private const string Joint = "NL00TEST0123456789";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private int _references;

    public QuestionListPageTests()
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.Settings["Auth:AllowedUsers:0"] = FakeUser;
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore Rules => _host.Services.GetRequiredService<RuleStore>();

    private OpenQuestions Open => _host.Services.GetRequiredService<OpenQuestions>();

    [Fact]
    public async Task Four_ticked_questions_go_on_one_line_with_a_rule_each_and_one_undo_takes_all_of_it_back()
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Supermarkt", 1, 96), .. Shop("Voorbeeld Bakker", 2, 41),
            .. Shop("Voorbeeld Slager", 3, 22), .. Shop("Voorbeeld Markt", 4, 14), .. Shop("Voorbeeld Kiosk", 5, 6)]);
        var browser = await SignedIn();
        var shown = await Get(browser, Page);

        var saved = await Save(browser, Page, $"{food}", Values(shown).Take(4), ("always", "true"));

        Assert.Contains("4 questions, 173 payments on Food", saved);
        Assert.Contains("4 rules from now on.", saved);
        Assert.Equal(4, Rules.All().Count);
        Assert.Equal(6, Store.Unplaced().Count);
        Assert.Equal(["Voorbeeld Kiosk"], Titles(saved));
        Assert.All(Store.Payments().Where(payment => payment.Parts.Count > 0),
            payment => Assert.Equal(food, Assert.Single(payment.Parts).LineId));

        var undone = await Post(browser, Page, $"{Page}?handler=Undo", ("key", Key(saved)));

        Assert.Contains("Undone: 173 payments are questions again. The rules of this answer are gone.", undone);
        Assert.Empty(Rules.All());
        Assert.Equal(179, Store.Unplaced().Count);
        Assert.Equal(5, Titles(undone).Count);
    }

    [Fact]
    public async Task Nothing_is_ticked_and_the_form_works_without_script()
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 3));
        var browser = await SignedIn();

        var shown = await Get(browser, Page);

        Assert.DoesNotMatch("name=\"Chosen\"[^>]*checked", shown);
        Assert.Contains($"<option value=\"{food}\"", shown);
        Assert.Contains(">Not in the budget</option>", shown);
        Assert.Contains("<button class=\"save\" form=\"many\">Save</button>", shown);
        Assert.Contains("3 payments</span><span class=\"n\">− € 30<small>,00</small></span>", shown);
        Assert.Contains(">Open</a>", shown);
    }

    [Fact]
    public async Task Without_the_tick_no_rules_are_made()
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 3));
        var browser = await SignedIn();

        var saved = await Save(browser, Page, $"{food}", Values(await Get(browser, Page)));

        Assert.Contains("1 question, 3 payments on Food", saved);
        Assert.Empty(Rules.All());
        Assert.Empty(Store.Unplaced());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task A_single_payment_gets_a_rule_only_when_the_user_sets_the_tick(bool every, int rules)
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Apotheek", 3, 1)]);
        var browser = await SignedIn();
        var fields = new List<(string, string)> { ("always", "true") };
        if (every)
            fields.Add(("every", "true"));

        var saved = await Save(browser, Page, $"{food}", Values(await Get(browser, Page)), [.. fields]);

        Assert.Equal(rules, Rules.All().Count);
        Assert.DoesNotContain("Another rule says something else", saved);
    }

    [Fact]
    public async Task A_refused_save_keeps_the_wish_for_a_rule_for_each_question()
    {
        Import(Shop("Voorbeeld Apotheek", 3, 1));
        var browser = await SignedIn();
        var shown = await Get(browser, Page);

        var refused = await Save(browser, Page, "", Values(shown), ("always", "true"), ("every", "true"));

        Assert.Matches("name=\"every\"[^>]*disabled", shown);
        Assert.Contains("name=\"every\"", refused);
        Assert.DoesNotMatch("name=\"every\"[^>]*disabled", refused);
    }

    [Fact]
    public async Task A_line_that_had_stopped_is_offered_while_a_shown_question_is_older_than_the_stop()
    {
        var food = AddLine("Household", "Food");
        _host.Services.GetRequiredService<BudgetStore>().StopLine(food, new DateOnly(2026, 6, 1), User);
        Import([Row("05-05-2026", "10,00", Counter(2), "Voorbeeld Bakker"),
            Row("05-12-2026", "10,00", Counter(3), "Voorbeeld Slager")]);
        var browser = await SignedIn();
        var shown = await Get(browser, Page);

        var saved = await Save(browser, Page, $"{food}", Values(await Get(browser, $"{Page}?zoek=bakker")));

        Assert.Contains($"<option value=\"{food}\"", shown);
        Assert.Contains("1 question, 1 payment on Food", saved);
    }

    [Fact]
    public async Task A_question_that_another_window_answered_stops_the_whole_save_and_is_named()
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2)]);
        var browser = await SignedIn();
        var values = Values(await Get(browser, Page));
        await Save(browser, Page, $"{food}", [values[0]]);

        var refused = await Save(browser, Page, $"{food}", values, ("always", "true"));

        Assert.Contains("Voorbeeld Bakker: already answered in another window. Nothing is saved.", refused);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Empty(Rules.All());
        Assert.Matches($"value=\"{values[1]}\" checked", refused);
    }

    [Fact]
    public async Task A_question_that_got_more_payments_is_not_saved_unseen()
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();
        var values = Values(await Get(browser, Page));
        Import(Shop("Voorbeeld Bakker", 2, 1));

        var refused = await Save(browser, Page, $"{food}", values);

        Assert.Contains("Voorbeeld Bakker: changed since this page was opened. Nothing is saved.", refused);
        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Theory]
    [InlineData(false, true, "Tick at least one question. Nothing is saved.")]
    [InlineData(true, false, "Choose a budget line. Nothing is saved.")]
    public async Task A_save_without_a_tick_or_a_line_says_what_is_missing(bool ticked, bool lined, string message)
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();
        var values = Values(await Get(browser, Page));

        var refused = await Save(browser, Page, lined ? $"{food}" : "", ticked ? values : []);

        Assert.Contains(message, refused);
        if (lined)
            Assert.Contains($"<option value=\"{food}\" selected", refused);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_line_that_had_stopped_on_the_date_of_a_payment_is_refused_by_name()
    {
        var food = AddLine("Household", "Food");
        _host.Services.GetRequiredService<BudgetStore>().StopLine(food, new DateOnly(2026, 1, 1), User);
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();

        var refused = await Save(browser, Page, $"{food}", Values(await Get(browser, Page)));

        Assert.Contains("This budget line cannot take Voorbeeld Bakker: it had stopped on the date of the payment.", refused);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task Undo_after_somebody_changed_a_payment_changes_nothing()
    {
        var food = AddLine("Household", "Food");
        var other = AddLine("Household", "Other");
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();
        var saved = await Save(browser, Page, $"{food}", Values(await Get(browser, Page)));
        var payment = Store.Payments()[0];
        Store.Correct(payment, new Placement.OnLines([(other, payment.Transaction.Amount)]), null, User);

        var refused = await Post(browser, Page, $"{Page}?handler=Undo", ("key", Key(saved)));
        var unknown = await Post(browser, Page, $"{Page}?handler=Undo", ("key", "gone"));

        Assert.Contains("Not undone: somebody changed a payment of this answer after it.", refused);
        Assert.Contains("This answer can no longer be undone here. Nothing is changed.", unknown);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_form_that_expired_saves_nothing_and_says_so()
    {
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent([]));

        Assert.Equal($"{Page}?fout=verlopen", response.Headers.Location!.OriginalString);
        Assert.Contains("The page had expired, so nothing is saved.", await Get(browser, $"{Page}?fout=verlopen"));
    }

    [Fact]
    public async Task The_search_the_chip_and_the_place_in_the_list_stay_after_saving()
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Supermarkt", 1, 5), .. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2),
            .. Shop("Andere Winkel", 4, 1)]);
        var account = Store.Accounts()[0].Id;
        var browser = await SignedIn();
        var here = $"{Page}?zoek=voorbeeld&rekening={account}";
        var shown = await Get(browser, here);

        var response = await Submit(browser, here, Page,
            ("Chosen", Values(shown)[1]), ("line", $"{food}"), ("zoek", "voorbeeld"), ("rekening", $"{account}"));
        var saved = await Get(browser, response.Headers.Location!.OriginalString);

        var last = Store.Unplaced().Last(payment => payment.Transaction.CounterName == "Voorbeeld Slager").Id;
        Assert.Matches($"^{Page}\\?zoek=voorbeeld&rekening={account}&melding=[0-9a-f]+#r{last}$",
            response.Headers.Location.OriginalString);
        Assert.Equal(["Voorbeeld Supermarkt", "Voorbeeld Slager"], Titles(saved));
        Assert.Contains("value=\"voorbeeld\" placeholder=\"Search, for example a shop\"", saved);
        Assert.Matches("class=\"chip on\"[^>]*>Lasten <small>3</small>", saved);
    }

    [Fact]
    public async Task A_question_that_may_belong_together_with_another_payment_is_not_in_the_list()
    {
        Import([Row("01-12-2026", "45,00", Counter(8), "Parking Voorbeeldstad"),
            Row("02-12-2026", "45,00", Counter(9), "Hanna Voorbeeld", "Bijschrijvingen"), .. Shop("Voorbeeld Bakker", 2, 1)]);
        var browser = await SignedIn();

        var shown = await Get(browser, Page);

        Assert.Equal(["Voorbeeld Bakker"], Titles(shown));
        Assert.Contains("href=\"/transacties/samen\">1 group of payments belongs together</a>", shown);
    }

    [Theory]
    [InlineData(10, "/transacties/vragen")]
    [InlineData(11, "/transacties/vragen/lijst")]
    public async Task The_menu_opens_the_list_when_there_are_more_than_10_questions(int questions, string link)
    {
        Import([.. Enumerable.Range(1, questions).SelectMany(number => Shop($"Voorbeeld Winkel {number}", number, 1))]);
        var browser = await SignedIn();

        var shown = await Get(browser, Page);
        var one = await Get(browser, "/transacties/vragen");

        Assert.Matches($"<a href=\"{link}\" aria-current[^>]*>Questions \\({questions}\\)</a>", shown);
        Assert.Contains("href=\"/transacties/vragen\">One at a time</a>", shown);
        Assert.Contains("href=\"/transacties/vragen/lijst\">All in a list</a>", one);
    }

    [Fact]
    public async Task With_300_questions_the_page_is_shown_and_saved_within_two_seconds()
    {
        var food = AddLine("Household", "Food");
        Import([.. Enumerable.Range(1, 300).SelectMany(number => Shop($"Voorbeeld Winkel {number}", number, 2))]);
        var browser = await SignedIn();
        await Get(browser, "/transacties");

        var watch = Stopwatch.StartNew();
        var shown = await Get(browser, Page);
        var showing = watch.Elapsed;
        var values = Values(shown);
        var token = shown;
        watch.Restart();
        var response = await browser.PostAsync(Page, Form(token,
            [("line", $"{food}"), ("always", "true"), .. values.Select(value => ("Chosen", value))]));
        var saved = await Get(browser, response.Headers.Location!.OriginalString);
        var saving = watch.Elapsed;

        Assert.Equal(300, values.Count);
        Assert.Contains("300 questions, 600 payments on Food", saved);
        Assert.True(showing < TimeSpan.FromSeconds(2), $"Shown in {showing}");
        Assert.True(saving < TimeSpan.FromSeconds(2), $"Saved in {saving}");
    }

    [Fact]
    public async Task Typing_finds_a_line_by_name_person_and_group_and_Enter_puts_the_chosen_questions_on_the_first()
    {
        Serve();
        var car = AddLine("Car", "Insurance");
        var sam = AddLine("Motorcycle", "Insurance", "Sam");
        AddLine("Home", "Insurance", part: "Contents");
        AddLine("Home", "Insurance", part: "Liability");
        Import([.. Shop("Voorbeeld Verzekeraar", 1, 2), .. Shop("Voorbeeld Bakker", 2, 1)]);
        await using var chrome = await Browse();

        Assert.Equal("true", await chrome.Evaluate("document.querySelector('.savebar').hidden"));
        await Click(chrome, "Voorbeeld Verzekeraar");
        Assert.Equal("1 chosen|2 payments, € 20,00|true|1 rule", await chrome.Evaluate(
            "[...document.querySelectorAll('.sum strong, .sum span')].map(e => e.textContent).join('|') + '|' + " +
            "document.querySelector('[name=always]').checked + '|' + document.querySelector('.rules').textContent"));

        await Type(chrome, "ins");
        Assert.Equal("InsuranceCar|Insurance, 2 partsHome|SamInsuranceMotorcycle", await Hits(chrome));
        await Type(chrome, "ins sam");
        Assert.Equal("SamInsuranceMotorcycle", await Hits(chrome));
        await Type(chrome, "zzz");
        Assert.Equal("No budget line with this name. Add a budget line|/budget/regel", await chrome.Evaluate(
            "document.querySelector('.hits').textContent + '|' + document.querySelector('.hits a').getAttribute('href')"));
        await Press(chrome, "Escape");
        Assert.Equal("true", await chrome.Evaluate("document.querySelector('.hits').hidden"));

        await Type(chrome, "ins");
        await Press(chrome, "ArrowDown");
        await Press(chrome, "ArrowUp");
        await Press(chrome, "Enter");
        await chrome.WaitFor("document.querySelector('.saved') !== null && document.readyState === 'complete'");

        Assert.All(Store.Payments().Where(payment => payment.Parts.Count > 0),
            payment => Assert.Equal(car, Assert.Single(payment.Parts).LineId));
        Assert.Single(Store.Unplaced());
        Assert.NotEqual(sam, car);

        await Click(chrome, "Voorbeeld Bakker");
        await chrome.Evaluate("document.querySelector('.find input').focus()");

        Assert.Equal("InsuranceCar", await Hits(chrome));
    }

    [Fact]
    public async Task A_part_that_Enter_takes_is_in_sight_when_its_whole_line_is_found_too()
    {
        Serve();
        AddLine("Transport", "Car insurance", part: "Insurance");
        AddLine("Transport", "Car insurance", part: "Costs");
        Import([.. Shop("Voorbeeld Loket", 1, 1)]);
        await using var chrome = await Browse();
        await Open_(chrome, "/transacties/vragen");

        await chrome.Evaluate("document.querySelector('.chooser .find').focus()");
        await chrome.Send("Input.insertText", new { text = "insurance" });

        Assert.Equal("Car insurance, Insurance|true", await chrome.Evaluate(
            "(mark => mark.dataset.name + '|' + mark.checkVisibility())(document.querySelector('.pick1.at'))"));
    }

    [Fact]
    public async Task On_the_page_of_one_question_Enter_takes_the_line_with_that_name_before_a_line_of_a_group_with_it()
    {
        Serve();
        AddLine("Energy and water", "Chimney sweep");
        AddLine("Garden", "Pond", part: "Water");
        AddLine("Garden", "Pond", part: "Pump");
        AddLine("Food", "Bread, milk");
        AddLine("Food", "Bread");
        AddLine("Household", "Fresh water");
        AddLine("Pool", "Chlorine");
        AddLine("Taxes", "Water board levy");
        var water = AddLine("Utilities", "Water", part: "Fixed");
        var used = AddLine("Utilities", "Water", part: "Used");
        AddLine("Zoo", "Big pool");
        AddLine("Zoo", "Filter", "Sam");
        Import([.. Shop("Voorbeeld Loket", 1, 1)]);
        await using var chrome = await Browse();
        await Open_(chrome, "/transacties/vragen");
        async Task<string> Marked(string text)
        {
            await chrome.Evaluate("(input => { input.focus(); input.select() })(document.querySelector('.chooser .find'))");
            await chrome.Send("Input.insertText", new { text });
            return await Mark();
        }
        Task<string> Mark() => chrome.Evaluate(
            "[...document.querySelectorAll('.pick1.at')].map(e => e.dataset.name + (e.checkVisibility() ? '' : ' (not in sight)')).join('|')");

        Assert.Equal("Chimney sweep", await Marked("energy"));
        Assert.Equal("Water board levy", await Marked("wat"));
        Assert.Equal("Water board levy", await Marked("water b"));
        Assert.Equal("Fresh water", await Marked("esh"));
        Assert.Equal("Pond, Pump", await Marked("pump"));
        Assert.Equal("Big pool", await Marked("pool"));
        Assert.Equal("Bread", await Marked("bread"));
        Assert.Contains("Filter", await Marked("sam"), StringComparison.Ordinal);
        Assert.Equal("", await Marked("zzz"));
        Assert.Equal("Water, all 2 parts", await Marked("water"));
        Assert.Equal("Enter takes Water, all 2 parts", await chrome.Evaluate("document.querySelector('.finding [role=status]').textContent"));
        await chrome.Evaluate("document.querySelector('.seg3 a').click()");
        Assert.Equal("", await Mark());
        Assert.Equal("Water, all 2 parts", await Marked("water"));
        await Press(chrome, "Enter");
        await chrome.WaitFor("document.querySelector('form.answer') === null && document.readyState === 'complete'");

        Assert.Equal([water, used], Assert.Single(Store.Payments()).Parts.Select(part => part.LineId!.Value).Order());
    }

    [Fact]
    public async Task With_the_keyboard_only_a_question_is_ticked_and_saved()
    {
        Serve();
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2)]);
        await using var chrome = await Browse();
        await chrome.Evaluate("document.querySelector('.mq input').focus()");

        await Press(chrome, "Enter");
        Assert.Equal(5, Store.Unplaced().Count);
        await Press(chrome, " ");
        Assert.Equal("1 chosen", await chrome.Evaluate("document.querySelector('.sum strong').textContent"));
        await chrome.Evaluate(
            "(window.sent = 0, document.addEventListener('submit', () => window.sent++), document.querySelector('[name=always]').focus())");
        await Press(chrome, "Enter");
        Assert.Equal("0", await chrome.Evaluate("window.sent"));
        await chrome.Evaluate("document.querySelector('.mq input').focus()");
        for (var tabs = 0; tabs < 10 && await chrome.Evaluate("document.activeElement.type") != "search"
             || await chrome.Evaluate("document.activeElement.closest('.savebar') !== null") != "true"; tabs++)
        {
            await Press(chrome, "Tab");
        }

        await Type(chrome, "foo", focus: false);
        await Press(chrome, "Enter");
        await chrome.WaitFor("document.querySelector('.saved') !== null && document.readyState === 'complete'");

        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Equal(food, Assert.Single(Store.Payments().First(payment => payment.Parts.Count > 0).Parts).LineId);
    }

    [Fact]
    public async Task All_below_with_a_search_and_a_range_with_Shift_tick_only_what_is_shown()
    {
        Serve();
        AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Supermarkt", 1, 4), .. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2),
            Row("03-12-2026", "900,00", Counter(9), "Andere Werkgever", "Bijschrijvingen")]);
        await using var chrome = await Browse();

        await Click(chrome, "Voorbeeld Supermarkt");
        await Click(chrome, "Voorbeeld Slager", shift: true);
        Assert.Equal("3 chosen", await chrome.Evaluate("document.querySelector('.sum strong').textContent"));
        await Click(chrome, "Andere Werkgever");
        Assert.Equal("10 payments, out € 90,00, in € 900,00",
            await chrome.Evaluate("document.querySelector('.sum span').textContent"));

        await Open_(chrome, $"{Page}?zoek=voorbeeld");
        await chrome.Evaluate("document.querySelector('.allbelow input').click()");

        Assert.Equal("3 chosen", await chrome.Evaluate("document.querySelector('.sum strong').textContent"));
        await chrome.Evaluate("document.querySelector('.outside').click()");
        await chrome.WaitFor("document.querySelector('.saved') !== null && document.readyState === 'complete'");

        Assert.Equal("Andere Werkgever", Assert.Single(Store.Unplaced()).Transaction.CounterName);
        Assert.Equal("3 questions, 9 payments not in the budget",
            await chrome.Evaluate("document.querySelector('.saved .what').textContent.trim()"));
    }

    [Fact]
    public async Task At_390_pixels_the_bar_leaves_half_of_the_screen_and_nothing_scrolls_sideways()
    {
        Serve();
        AddLine("Household", "Food and drinks for the whole household", amount: 10m);
        AddLine("Household", "Household goods for the kitchen", "Sam", amount: 10m);
        Import([.. Enumerable.Range(1, 20).SelectMany(number => Shop($"Voorbeeld Winkel met een lange naam {number}", number, 2))]);
        await using var chrome = await Browse();

        await Click(chrome, "Voorbeeld Winkel met een lange naam 1");

        Assert.Equal("2", await chrome.Evaluate(
            "[...document.querySelectorAll('.best button')].filter(button => button.offsetHeight >= 44).length"));
        Assert.Equal("true true", await chrome.Evaluate(
            "`${document.querySelector('.savebar').offsetHeight <= innerHeight / 2} " +
            "${document.documentElement.scrollWidth <= innerWidth}`"));
    }

    private long AddLine(string group, string name, string owner = "joint", string? part = null, decimal amount = 20m) =>
        _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine(owner, group, name, part, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private static string Counter(int number) => $"NL00TEST{number:0000000000}";

    private string[] Shop(string name, int counter, int payments) =>
        Enumerable.Range(0, payments)
            .Select(index => Row($"{index % 27 + 1:00}-{index % 11 + 1:00}-2026", "10,00", Counter(counter), name))
            .ToArray();

    private string Row(string date, string amount, string counter, string name, string direction = "Afschrijvingen") =>
        $"{Joint};{date};EUR;{direction};{amount};{counter};{name};Betaalautomaat;Aankoop;;;R{++_references:000000}";

    private void Import(string[] rows)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Joint, "Lasten", AccountKind.Bills, "joint");

        Store.Import(KnabCsv.Read(new StringReader(string.Join('\n', [Header, .. rows]))).Transactions, "made-up.csv", User);
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await TemporaryHost.Submit(browser, "/aanmelden", "/aanmelden", ("nep", ""));
        return browser;
    }

    private static async Task<string> Get(HttpClient browser, string url)
    {
        var response = await browser.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static FormUrlEncodedContent Form(string html, IEnumerable<(string Name, string Value)> fields) => new(fields
        .Select(field => KeyValuePair.Create(field.Name, field.Value))
        .Append(KeyValuePair.Create("__RequestVerificationToken", Token().Match(html).Groups[1].Value)));

    private static Task<HttpResponseMessage> Submit(
        HttpClient browser, string page, string action, params (string, string)[] fields) =>
        TemporaryHost.Submit(browser, page, action, fields);

    private static async Task<string> Post(HttpClient browser, string page, string action, params (string, string)[] fields)
    {
        var response = await Submit(browser, page, action, fields);
        return response.StatusCode == HttpStatusCode.Redirect
            ? await Get(browser, response.Headers.Location!.OriginalString)
            : WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static Task<string> Save(
        HttpClient browser, string page, string line, IEnumerable<string> chosen, params (string, string)[] fields) =>
        Post(browser, page, Page, [("line", line), .. chosen.Select(value => ("Chosen", value)), .. fields]);

    private static List<string> Values(string html) =>
        Chosen().Matches(html).Select(match => match.Groups[1].Value).ToList();

    private static List<string> Titles(string html) =>
        Name().Matches(html).Select(match => match.Groups[1].Value).ToList();

    private static string Key(string page) => Regex.Match(page, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;

    private string _address = "";

    private void Serve()
    {
        _host.UseKestrel(0);
        _host.StartServer();
        var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _address = $"http://localhost:{new Uri(address).Port}";
    }

    private async Task<Chrome> Browse()
    {
        var chrome = await Chrome.Start();
        await chrome.Send("Emulation.setFocusEmulationEnabled", new { enabled = true });
        await chrome.Send("Emulation.setDeviceMetricsOverride",
            new { width = 390, height = 800, deviceScaleFactor = 1, mobile = false });
        await chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden" });
        await chrome.WaitFor("document.querySelector('button[name=nep]') !== null && document.readyState === 'complete'");
        await chrome.Evaluate("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor("location.pathname === '/' && document.readyState === 'complete'");
        await Open_(chrome, Page);
        return chrome;
    }

    private async Task Open_(Chrome chrome, string path)
    {
        await chrome.Evaluate("window.old = true");
        await chrome.Send("Page.navigate", new { url = _address + path });
        await chrome.WaitFor("window.old === undefined && document.readyState === 'complete'");
    }

    private static Task Click(Chrome chrome, string name, bool shift = false) => chrome.Evaluate(
        "[...document.querySelectorAll('.mq .nm')].find(e => e.firstChild.textContent === " +
        string.Create(CultureInfo.InvariantCulture, $"'{name}').dispatchEvent(") +
        $"new MouseEvent('click', {{ bubbles: true, cancelable: true, shiftKey: {(shift ? "true" : "false")} }}))");

    private static async Task Type(Chrome chrome, string text, bool focus = true)
    {
        if (focus)
            await chrome.Evaluate("(input => { input.focus(); input.select() })(document.querySelector('.find input'))");
        await chrome.Send("Input.insertText", new { text });
    }

    private static Task<string> Hits(Chrome chrome) =>
        chrome.Evaluate("[...document.querySelectorAll('.hit')].map(e => e.textContent).join('|')");

    private static async Task Press(Chrome chrome, string key)
    {
        var (code, text) = key switch
        {
            "Enter" => (13, "\r"),
            " " => (32, " "),
            "Tab" => (9, ""),
            "Escape" => (27, ""),
            "ArrowDown" => (40, ""),
            "ArrowUp" => (38, ""),
            _ => throw new ArgumentOutOfRangeException(nameof(key)),
        };
        await chrome.Send("Input.dispatchKeyEvent",
            new { type = "keyDown", key, windowsVirtualKeyCode = code, text });
        await chrome.Send("Input.dispatchKeyEvent", new { type = "keyUp", key, windowsVirtualKeyCode = code });
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("name=\"Chosen\" value=\"([0-9,]+)\"")]
    private static partial Regex Chosen();

    [GeneratedRegex("<span class=\"nm\">([^<]+)<small>")]
    private static partial Regex Name();
}
