using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed partial class ToDoPageTests : IDisposable
{
    private const string FakeUser = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";
    private const string Page = "/transacties?toon=te-doen";
    private const string Tick = "/transacties?handler=Tick";
    private const string Undo = "/transacties?handler=Undo";
    private const string Joint = "NL00TEST0123456789";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private int _references;

    private readonly SharedBrowser shared;

    public ToDoPageTests(SharedBrowser browser)
    {
        shared = browser;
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

        Assert.Contains("173 payments on Food.", saved);
        Assert.Contains("4 rules from now on.", saved);
        Assert.Equal(4, Rules.All().Count);
        Assert.Equal(6, Store.Unplaced().Count);
        Assert.Equal(["Voorbeeld Kiosk"], Titles(saved));
        Assert.All(Store.Payments().Where(payment => payment.Parts.Count > 0),
            payment => Assert.Equal(food, Assert.Single(payment.Parts).LineId));

        var undone = await Post(browser, Page, Undo, ("key", Key(saved)));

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

        Assert.DoesNotMatch("name=\"(Chosen|Group)\"[^>]*checked", shown);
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

        Assert.Contains("3 payments on Food.", saved);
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

        var saved = await Save(browser, Page, $"{food}", Values(await Get(browser, $"{Page}&zoek=bakker")));

        Assert.Contains($"<option value=\"{food}\"", shown);
        Assert.Contains("1 payment on Food.", saved);
    }

    [Fact]
    public async Task A_question_that_another_window_answered_is_left_out_and_named()
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2)]);
        var browser = await SignedIn();
        var values = Values(await Get(browser, Page));
        await Save(browser, Page, $"{food}", [values[0]]);

        var saved = await Save(browser, Page, $"{food}", values);

        Assert.Contains("2 payments on Food.", saved);
        Assert.Contains("Voorbeeld Bakker: already answered in another window, left out.", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task Only_questions_that_another_window_answered_save_nothing_and_say_so()
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 3));
        var browser = await SignedIn();
        var values = Values(await Get(browser, Page));
        await Save(browser, Page, $"{food}", values);

        var refused = await Save(browser, Page, $"{food}", values, ("always", "true"));

        Assert.Contains("Voorbeeld Bakker: already answered in another window. Nothing is saved.", refused);
        Assert.Empty(Rules.All());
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
    [InlineData(false, true, "Tick at least one payment. Nothing is saved.")]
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

        var refused = await Post(browser, Page, Undo, ("key", Key(saved)));
        var unknown = await Post(browser, Page, Undo, ("key", "gone"));

        Assert.Contains("Not undone: somebody changed a payment of this answer after it.", refused);
        Assert.Contains("This answer can no longer be undone here. Nothing is changed.", unknown);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_form_that_expired_saves_nothing_and_says_so()
    {
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();

        var response = await browser.PostAsync(Tick, new FormUrlEncodedContent([]));

        Assert.Equal("/transacties?fout=verlopen", response.Headers.Location!.OriginalString);
        Assert.Contains("The page had expired, so nothing is saved.", await Get(browser, "/transacties?fout=verlopen"));
    }

    [Fact]
    public async Task The_search_the_chip_and_the_place_in_the_list_stay_after_saving()
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Supermarkt", 1, 5), .. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2),
            .. Shop("Andere Winkel", 4, 1)]);
        var account = Store.Accounts()[0].Id;
        var browser = await SignedIn();
        var here = $"{Page}&zoek=voorbeeld&rekening={account}";
        var shown = await Get(browser, here);

        var response = await Submit(browser, here, Tick,
            ("Group", Values(shown)[1]), ("line", $"{food}"), ("terug", $"/transacties?zoek=voorbeeld&rekening={account}&toon=te-doen"),
            ("rij", Order(shown)));
        var saved = await Get(browser, response.Headers.Location!.OriginalString);

        var last = Store.Unplaced().Last(payment => payment.Transaction.CounterName == "Voorbeeld Slager").Id;
        Assert.Matches($"^/transacties\\?zoek=voorbeeld&rekening={account}&toon=te-doen&melding=[0-9a-f]+#g{last}$",
            response.Headers.Location.OriginalString);
        Assert.Equal(["Voorbeeld Supermarkt", "Voorbeeld Slager"], Titles(saved));
        Assert.Contains("value=\"voorbeeld\" placeholder=\"Search a name, an amount or a budget line\"", saved);
        Assert.Matches("class=\"chip on\"[^>]*>Lasten <small>8</small>", saved);
    }

    [Fact]
    public async Task What_is_to_do_is_limited_to_the_accounts_of_one_person_and_stays_so_after_saving()
    {
        var food = AddLine("Household", "Food");
        var sport = AddLine("Free time", "Sport", "Sam");
        Import([.. Shop("Voorbeeld Supermarkt", 1, 5), .. Shop("Voorbeeld Bakker", 2, 2)]);
        ImportFrom("NL00TEST0000000077", "Sam's account", "Sam",
            [.. Shop("Voorbeeld Sportclub", 3, 3), .. Shop("Voorbeeld Kiosk", 4, 1)]);
        var browser = await SignedIn();
        var mine = $"{Page}&wie=Sam";

        var all = await Get(browser, Page);
        var sam = await Get(browser, mine);
        var joint = await Get(browser, $"{Page}&wie=joint");

        Assert.Equal(4, Titles(all).Count);
        Assert.Matches("href=\"/transacties\\?toon=te-doen&wie=Sam\"[^>]*>Sam <b>4</b>", all);
        Assert.Matches("href=\"/transacties\\?toon=te-doen&wie=joint\"[^>]*>Joint <b>7</b>", all);
        Assert.Equal(["Voorbeeld Sportclub", "Voorbeeld Kiosk"], Titles(sam));
        Assert.Matches("class=\"chip on\" href=\"/transacties\\?toon=te-doen\"[^>]*>Sam <b>4</b>", sam);
        Assert.Matches("class=\"chip on\"[^>]*>To do <b>11</b>", sam);
        Assert.Contains("All accounts <small>4</small>", sam);
        Assert.DoesNotContain(">Lasten <small>", sam);
        Assert.Equal(["Voorbeeld Supermarkt", "Voorbeeld Bakker"], Titles(joint));
        Assert.Matches("<span class=\"on\">\\s*<b class=\"person\">Sam</b>\\s*<span>Sam's account</span>\\s*</span>", all);
        Assert.Matches("<dt>Paid from</dt>\\s*<dd>\\s*<span>Lasten</span>", joint);

        var response = await Submit(browser, mine, Tick,
            ("Group", Values(sam)[0]), ("line", $"{sport}"), ("terug", mine), ("rij", Order(sam)));
        var saved = await Get(browser, response.Headers.Location!.OriginalString);

        Assert.Equal(["Voorbeeld Kiosk"], Titles(saved));
        Assert.Equal(3, Store.Payments().Count(payment => payment.Parts.Any(part => part.LineId == sport)));
        Assert.DoesNotContain(Store.Payments(), payment => payment.Parts.Any(part => part.LineId == food));
    }

    [Fact]
    public async Task One_at_a_time_starts_with_the_person_of_the_list()
    {
        Import(Shop("Voorbeeld Supermarkt", 1, 5));
        ImportFrom("NL00TEST0000000077", "Sam's account", "Sam", Shop("Voorbeeld Kiosk", 4, 1));
        var browser = await SignedIn();

        var all = await Get(browser, $"/transacties/vragen?lijst={Uri.EscapeDataString(Page)}");
        var sam = await Get(browser, $"/transacties/vragen?lijst={Uri.EscapeDataString($"{Page}&wie=Sam")}");

        Assert.Contains("Voorbeeld Supermarkt", all);
        Assert.DoesNotContain("Voorbeeld Kiosk", all);
        Assert.Contains("Voorbeeld Kiosk", sam);
        Assert.DoesNotContain("Voorbeeld Supermarkt", sam);
        Assert.Matches(", from\\s*<b class=\"person\">Sam</b>\\s*<span>Sam's account</span>", sam);
        Assert.Matches(", from\\s*<span>Lasten</span>", all);
    }

    [Fact]
    public async Task Skip_goes_on_after_the_last_question_of_the_chosen_person()
    {
        Import([.. Shop("Voorbeeld Supermarkt", 1, 5), .. Shop("Voorbeeld Bakker", 2, 2)]);
        ImportFrom("NL00TEST0000000077", "Sam's account", "Sam", Shop("Voorbeeld Kiosk", 4, 1));
        var browser = await SignedIn();
        var list = $"lijst={Uri.EscapeDataString($"{Page}&wie=Sam")}";
        var first = await Get(browser, $"/transacties/vragen?{list}");

        var skip = Regex.Match(first, "href=\"([^\"]*later=[^\"]*)\">Skip</a>").Groups[1].Value;
        var next = await Get(browser, skip);

        Assert.Contains("Voorbeeld Kiosk", first);
        Assert.DoesNotContain("Voorbeeld Kiosk", next);
        Assert.Contains("Voorbeeld Supermarkt", next);
    }

    [Fact]
    public async Task A_question_over_two_accounts_names_both_and_the_account_of_each_payment()
    {
        AddLine("Free time", "Sport", "Sam");
        Import(Shop("Voorbeeld Kiosk", 4, 2));
        ImportFrom("NL00TEST0000000077", "Sam's account", "Sam", Shop("Voorbeeld Kiosk", 4, 1));
        var browser = await SignedIn();

        var shown = await Get(browser, Page);
        var one = await Get(browser, "/transacties/vragen");

        Assert.Equal(["Voorbeeld Kiosk"], Titles(shown));
        Assert.Matches("Joint <b>2</b>", shown);
        Assert.Matches("Sam <b>1</b>", shown);
        Assert.Equal(2, Regex.Count(one, "<span>Sam's account</span>"));
        Assert.Equal(3, Regex.Count(one, "<span>Lasten</span>"));
    }

    [Fact]
    public async Task Open_on_a_row_asks_about_every_payment_of_the_row_also_when_its_account_waits_for_one_answer()
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 1));
        var pot = Store.AddAccount("NL00TEST0000000077", "Groceries account", AccountKind.Pot, "joint");
        var rows = Shop("Voorbeeld Markt", 4, 4).Select(row => row.Replace(Joint, "NL00TEST0000000077", StringComparison.Ordinal));
        Store.Import(KnabCsv.Read(new StringReader(string.Join('\n', [Header, .. rows]))).Transactions, "made-up.csv", User);
        Store.SetPurpose(pot, new AccountPurpose(pot, [food]), User);
        var browser = await SignedIn();
        var list = await Get(browser, Page);

        var open = Regex.Match(list, "href=\"(/transacties/vragen\\?vraag=[^\"]*)\" aria-label=\"Open Voorbeeld Markt\"").Groups[1].Value;
        var asked = await Get(browser, open);

        Assert.Contains("4 payments of € 10,00", asked);
        Assert.Contains($"{Page}#g{Regex.Match(open, "vraag=([0-9]+)").Groups[1].Value}\">All in a list</a>", asked);
    }

    [Fact]
    public async Task A_row_with_one_paid_back_payment_says_how_many_and_makes_no_rule_by_itself()
    {
        Import([.. Shop("Voorbeeld Parking", 8, 3), Row("20-12-2026", "12,00", Counter(8), "Voorbeeld Parking"),
            Row("21-12-2026", "12,00", Counter(9), "Hanna Voorbeeld", "Bijschrijvingen")]);
        var browser = await SignedIn();

        var shown = await Get(browser, Page);

        Assert.Contains("class=\"hint1\">1 of 4 with Hanna Voorbeeld?</small>", shown);
        Assert.DoesNotContain("data-repeats=\"true\"", shown);
    }

    [Fact]
    public async Task One_at_a_time_is_offered_only_when_it_has_a_question()
    {
        Import([Row("01-12-2026", "45,00", Counter(8), "Parking Voorbeeldstad"),
            Row("02-12-2026", "45,00", Counter(9), "Hanna Voorbeeld", "Bijschrijvingen")]);
        var browser = await SignedIn();

        var pair = await Get(browser, Page);
        Import(Shop("Voorbeeld Bakker", 2, 1));
        var more = await Get(browser, Page);

        Assert.DoesNotContain(">One at a time</a>", pair);
        Assert.Contains(">One at a time</a>", more);
    }

    [Fact]
    public async Task A_question_that_may_belong_together_with_another_payment_says_so_in_the_list()
    {
        Import([Row("01-12-2026", "45,00", Counter(8), "Parking Voorbeeldstad"),
            Row("02-12-2026", "45,00", Counter(9), "Hanna Voorbeeld", "Bijschrijvingen"), .. Shop("Voorbeeld Bakker", 2, 1)]);
        var browser = await SignedIn();

        var shown = await Get(browser, Page);

        Assert.Equal(3, Titles(shown).Count);
        Assert.Contains("class=\"hint1\">with Hanna Voorbeeld?</small>", shown);
        Assert.Contains("class=\"hint1\">with Parking Voorbeeldstad?</small>", shown);
        Assert.Contains("href=\"/transacties/samen\">Belong together <b>1</b></a>", shown);
    }

    [Fact]
    public async Task The_menu_opens_what_is_to_do_with_its_number_and_one_at_a_time_goes_back_to_the_same_row()
    {
        Import([.. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 1)]);
        var browser = await SignedIn();
        var search = "/transacties?zoek=slager&toon=te-doen";

        var shown = await Get(browser, search);
        var one = await Get(browser, $"/transacties/vragen?lijst={Uri.EscapeDataString(search)}");

        Assert.Matches(
            "<a class=\"place\" href=\"/transacties\\?toon=te-doen\" title=\"To do\" aria-current=\"page\">(?:(?!</a>).)*<span class=\"count\">4</span></a>",
            shown);
        Assert.DoesNotContain(">Questions", Regex.Match(shown, "<nav class=\"menu\".*?</nav>", RegexOptions.Singleline).Value);
        Assert.Contains($"href=\"/transacties/vragen?lijst={Uri.EscapeDataString(search)}\">One at a time</a>", shown);
        var latest = Store.Unplaced().Last(payment => payment.Transaction.CounterName == "Voorbeeld Bakker").Id;
        Assert.Contains($"href=\"{search}#g{latest}\">All in a list</a>", one);
    }

    [Theory]
    [InlineData("/transacties/vragen/lijst", "/transacties?toon=te-doen")]
    [InlineData("/transacties/vragen/lijst?zoek=bak%20ker&rekening=3", "/transacties?toon=te-doen&zoek=bak%20ker&rekening=3")]
    public async Task An_old_address_from_a_bookmark_goes_to_what_is_to_do_with_its_filters(string old, string now)
    {
        var browser = await SignedIn();

        var response = await browser.GetAsync(old);

        Assert.Equal(now, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task With_300_questions_the_page_is_shown_and_saved_within_two_seconds_of_processor_time()
    {
        var food = AddLine("Household", "Food");
        Import([.. Enumerable.Range(1, 300).SelectMany(number => Shop($"Voorbeeld Winkel {number}", number, 2))]);
        var browser = await SignedIn();
        await Get(browser, "/transacties");

        var before = Environment.CpuUsage.TotalTime;
        var shown = await Get(browser, Page);
        var showing = Environment.CpuUsage.TotalTime - before;
        var values = Values(shown);
        var token = shown;
        before = Environment.CpuUsage.TotalTime;
        var response = await browser.PostAsync(Tick, Form(token,
            [("line", $"{food}"), ("always", "true"), ("terug", Page), .. values.Select(value => ("Group", value))]));
        var saved = await Get(browser, response.Headers.Location!.OriginalString);
        var saving = Environment.CpuUsage.TotalTime - before;

        Assert.Equal(300, values.Count);
        Assert.Contains("600 payments on Food.", saved);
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

        Assert.Equal("true", await chrome.Text("document.querySelector('.savebar').hidden"));
        await Click(chrome, "Voorbeeld Verzekeraar");
        Assert.Equal("2 payments, € 20,00||true|1 rule", await chrome.Text(
            "[...document.querySelectorAll('.sum strong, .sum span')].map(e => e.textContent).join('|') + '|' + " +
            "document.querySelector('[name=always]').checked + '|' + document.querySelector('.rules').textContent"));

        await Type(chrome, "ins");
        Assert.Equal("InsuranceCar|Insurance, 2 partsHome|SamInsuranceMotorcycle", await Hits(chrome));
        await Type(chrome, "ins sam");
        Assert.Equal("SamInsuranceMotorcycle", await Hits(chrome));
        await Type(chrome, "zzz");
        Assert.Equal("No budget line with this name. Add a budget line|/budget/regel", await chrome.Text(
            "document.querySelector('.hits').textContent + '|' + document.querySelector('.hits a').getAttribute('href')"));
        await Press(chrome, "Escape");
        Assert.Equal("true", await chrome.Text("document.querySelector('.hits').hidden"));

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
        await chrome.Text("document.querySelector('.find input').focus()");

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

        await chrome.Text("document.querySelector('.chooser .find').focus()");
        await chrome.Send("Input.insertText", new { text = "insurance" });

        Assert.Equal("Car insurance, Insurance|true", await chrome.Text(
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
            await chrome.Text("(input => { input.focus(); input.select() })(document.querySelector('.chooser .find'))");
            await chrome.Send("Input.insertText", new { text });
            return await Mark();
        }
        Task<string> Mark() => chrome.Text(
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
        Assert.Equal("Enter takes Water, all 2 parts", await chrome.Text("document.querySelector('.finding [role=status]').textContent"));
        await chrome.Text("document.querySelector('.seg3 a').click()");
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
        await chrome.Text("document.querySelector('.duerow > .tickbox input').focus()");

        await Press(chrome, "Enter");
        Assert.Equal(5, Store.Unplaced().Count);
        await Press(chrome, " ");
        Assert.Equal("3 payments, € 30,00", await chrome.Text("document.querySelector('.sum strong').textContent"));
        await chrome.Text(
            "(window.sent = 0, document.addEventListener('submit', () => window.sent++), document.querySelector('[name=always]').focus())");
        await Press(chrome, "Enter");
        Assert.Equal("0", await chrome.Text("window.sent"));
        await chrome.Text("document.querySelector('.duerow > .tickbox input').focus()");
        for (var tabs = 0; tabs < 10 && await chrome.Text("document.activeElement.type") != "search"
             || await chrome.Text("document.activeElement.closest('.savebar') !== null") != "true"; tabs++)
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
        Assert.Equal("9 payments, € 90,00", await chrome.Text("document.querySelector('.sum strong').textContent"));
        await Click(chrome, "Andere Werkgever");
        Assert.Equal("10 payments, out € 90,00, in € 900,00",
            await chrome.Text("document.querySelector('.sum strong').textContent"));

        await Open_(chrome, $"{Page}&zoek=voorbeeld");
        await chrome.Text("document.querySelector('.allticks input').click()");

        Assert.Equal("9 payments, € 90,00", await chrome.Text("document.querySelector('.sum strong').textContent"));
        await chrome.Text("document.querySelector('.outside').click()");
        await chrome.WaitFor("document.querySelector('.saved') !== null && document.readyState === 'complete'");

        Assert.Equal("Andere Werkgever", Assert.Single(Store.Unplaced()).Transaction.CounterName);
        Assert.Equal("9 payments not in the budget.",
            await chrome.Text("document.querySelector('.saved p').textContent.trim()"));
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

        Assert.Equal("2", await chrome.Text(
            "[...document.querySelectorAll('.best button')].filter(button => button.offsetHeight >= 44).length"));
        Assert.Equal("true true", await chrome.Text(
            "`${document.querySelector('.savebar').offsetHeight <= innerHeight / 2} " +
            "${document.documentElement.scrollWidth <= innerWidth}`"));
    }

    [Fact]
    public async Task Twenty_payments_of_different_shops_get_one_line_with_one_press_and_undo_takes_it_back()
    {
        Serve();
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 99, 1));
        var earlier = Store.Unplaced()[0].Id;
        Store.Place(earlier, new Placement.OnLines([(food, -10m)]), new PlacedBy.Person(User));
        Import([.. Enumerable.Range(1, 20).SelectMany(number => Shop($"Voorbeeld Winkel {number}", number, 1))]);
        await using var chrome = await Browse();

        await chrome.Text("document.querySelector('.allticks input').click()");
        Assert.Equal("20 payments, € 200,00|0 rules", await chrome.Text(
            "document.querySelector('.sum strong').textContent + '|' + document.querySelector('.rules').textContent"));
        await chrome.Text("document.querySelector('.best button').click()");
        await chrome.WaitFor("document.querySelector('.saved') !== null && document.readyState === 'complete'");

        Assert.Equal("20 payments on Food.", await chrome.Text("document.querySelector('.saved p').textContent.trim()"));
        Assert.Empty(Store.Unplaced());
        Assert.Empty(Rules.All());

        await chrome.Text("document.querySelector('.saved .undo').click()");
        await chrome.WaitFor("document.querySelector('.saved p')?.textContent.startsWith('Undone') === true");

        Assert.Equal(20, Store.Unplaced().Count);
        Assert.Equal(food, Assert.Single(Store.Payments().Single(payment => payment.Id == earlier).Parts).LineId);
    }

    [Fact]
    public async Task Ticked_payments_with_a_line_change_and_those_that_keep_what_they_have_are_left_out_until_undo()
    {
        var food = AddLine("Household", "Food");
        var other = AddLine("Household", "Other");
        Import([.. Shop("Voorbeeld Bakker", 2, 2), .. Shop("Voorbeeld Slager", 3, 1), .. Shop("Voorbeeld Markt", 4, 1),
            .. Shop("Voorbeeld Kiosk", 5, 1), .. Shop("Voorbeeld Spaarrekening", 6, 1),
            Row("03-12-2026", "900,00", Counter(9), "Hanna Voorbeeld", "Bijschrijvingen")]);
        var pot = Store.AddAccount(Counter(50), "Sparen", AccountKind.Pot, "joint");
        var joint = Store.AddAccount(Counter(51), "Samen", AccountKind.Joint, "joint");
        long Of(string name) => Store.Payments().First(payment => payment.Transaction.CounterName == name).Id;
        Store.Place(Of("Voorbeeld Slager"), new Placement.OnLines([(other, -10m)]), new PlacedBy.Person(User));
        Store.Place(Of("Voorbeeld Markt"), new Placement.OnLines([(other, -4m), (food, -6m)]), new PlacedBy.Person(User));
        Store.Place(Of("Voorbeeld Spaarrekening"), new Placement.Transfer(pot), new PlacedBy.Person(User));
        var before = Store.Payments();
        var browser = await SignedIn();
        var shown = await Get(browser, "/transacties");
        var every = Regex.Matches(shown, "name=\"Chosen\" value=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToList();

        var saved = await Post(browser, "/transacties", Tick,
            [("line", $"{food}"), ("terug", "/transacties"), .. every.Select(value => ("Chosen", value))]);

        Assert.Contains("5 payments on Food.", saved);
        Assert.Contains("Left out, they keep what they have: 2 payments.", saved);
        Assert.All(Store.Payments().Where(payment => payment.Transaction.CounterName is not ("Voorbeeld Markt" or "Voorbeeld Spaarrekening")),
            payment => Assert.Equal(food, Assert.Single(payment.Parts).LineId));

        var undone = await Post(browser, "/transacties", Undo, ("key", Key(saved)), ("terug", "/transacties"));

        Assert.Contains("Undone:", undone);
        Assert.Equal(before.Select(payment => string.Join(';', payment.Parts)),
            Store.Payments().Select(payment => string.Join(';', payment.Parts)));
        Assert.NotEqual(joint, pot);
    }

    [Fact]
    public async Task A_ticked_deposit_and_a_ticked_settled_payment_are_left_out_and_stay_as_they_were()
    {
        var food = AddLine("Household", "Food");
        Store.AddAccount(Joint, "Samen", AccountKind.Joint, "joint");
        Import([.. Shop("Voorbeeld Bakker", 2, 1),
            Row("01-12-2026", "900,00", Counter(9), "Hanna Voorbeeld", "Bijschrijvingen"),
            Row("02-12-2026", "30,00", Counter(3), "Gemeente Voorbeeld"),
            Row("03-12-2026", "30,00", Counter(4), "Kim Voorbeeld", "Bijschrijvingen")]);
        StoredTransaction Of(string name) => Store.Unplaced().Single(payment => payment.Transaction.CounterName == name);
        Store.Place(Of("Hanna Voorbeeld").Id, new Placement.Deposit("Sam", new DateOnly(2026, 12, 1)), new PlacedBy.Person(User));
        _host.Services.GetRequiredService<SettlementStore>().Settle(
            [new Together(Of("Gemeente Voorbeeld"), [Of("Kim Voorbeeld")], PaidWith.PaidBack, null, 0m)], User);
        var before = Store.Payments().Where(payment => payment.Parts.Count > 0).ToList();
        var browser = await SignedIn();
        var shown = await Get(browser, "/transacties");
        var every = Regex.Matches(shown, "name=\"Chosen\" value=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToList();

        var saved = await Post(browser, "/transacties", Tick,
            [("line", $"{food}"), ("terug", "/transacties"), .. every.Select(value => ("Chosen", value))]);

        Assert.Equal(4, every.Count);
        Assert.Contains("1 payment on Food.", saved);
        Assert.Contains("Left out, they keep what they have: 3 payments.", saved);
        Assert.Equal(before.Select(payment => string.Join(';', payment.Parts)),
            before.Select(payment => string.Join(';', Store.Payments().Single(now => now.Id == payment.Id).Parts)));
    }

    [Fact]
    public async Task Ticked_payments_on_a_personal_line_name_the_person_in_the_saved_message()
    {
        var insurance = AddLine("Motorcycle", "Insurance", "Sam");
        Import(Shop("Voorbeeld Verzekeraar", 1, 3));
        var browser = await SignedIn();

        var saved = await Save(browser, Page, $"{insurance}", Values(await Get(browser, Page)));

        Assert.Contains("3 payments on Sam: Insurance.", saved);
    }

    [Fact]
    public async Task A_group_and_a_single_payment_of_another_group_are_saved_with_a_rule_for_the_group_only()
    {
        var food = AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Bakker", 2, 3), .. Shop("Voorbeeld Slager", 3, 2)]);
        var browser = await SignedIn();
        var shown = await Get(browser, Page);
        var single = Regex.Matches(shown, "name=\"Chosen\" value=\"([^\"]+)\"[^>]*aria-label=\"Tick Voorbeeld Slager")[0]
            .Groups[1].Value;

        var saved = await Post(browser, Page, Tick, ("line", $"{food}"), ("always", "true"), ("terug", Page),
            ("Group", Values(shown)[0]), ("Chosen", single));

        Assert.Contains("4 payments on Food.", saved);
        Assert.Contains("1 rule from now on.", saved);
        Assert.Single(Rules.All());
        Assert.Single(Store.Unplaced());
    }

    [Theory]
    [InlineData("date", "Voorbeeld Slager|Voorbeeld Bakker", "Newest first")]
    [InlineData("count", "Voorbeeld Bakker|Voorbeeld Slager", "Most payments first")]
    public async Task The_chosen_order_of_what_is_to_do_is_remembered(string sort, string order, string chip)
    {
        Import([.. Shop("Voorbeeld Bakker", 2, 3), Row("28-12-2026", "10,00", Counter(3), "Voorbeeld Slager")]);
        var browser = await SignedIn();

        await Get(browser, $"{Page}&sort={sort}");
        var later = await Get(browser, Page);

        Assert.Equal(order, string.Join('|', Titles(later)));
        Assert.Contains($">{chip}</a>", later);
    }

    [Fact]
    public async Task The_number_is_the_same_in_the_menu_on_the_chip_and_on_the_start_page_with_an_account_that_waits()
    {
        var food = AddLine("Household", "Food");
        Import(Shop("Voorbeeld Bakker", 2, 3));
        var pot = Store.AddAccount("NL00TEST0000000077", "Groceries account", AccountKind.Pot, "joint");
        Store.Import(KnabCsv.Read(new StringReader($"{Header}\nNL00TEST0000000077;01-12-2026;EUR;Afschrijvingen;5,00;" +
            $"{Counter(4)};Voorbeeld Markt;Betaalautomaat;Aankoop;;;P1")).Transactions, "made-up.csv", User);
        Store.SetPurpose(pot, new AccountPurpose(pot, [food]), User);
        var account = Store.Accounts().Single(known => known.Number == Joint).Id;
        _host.Services.GetRequiredService<BalanceStore>().Add(new Balance(account, new DateOnly(2026, 12, 30), 500m, User));
        var browser = await SignedIn();

        var list = await Get(browser, Page);
        var start = await Get(browser, "/");

        Assert.Contains(">To do</span> <span class=\"count\">4</span></a>", list);
        Assert.Contains("To do <b>4</b></a>", list);
        Assert.Contains($"href=\"/transacties/rekeningen#held-{pot}\">Groceries account <b>1</b></a>", list);
        Assert.Contains("4 payments are still to do.", start);
        Assert.Matches("Joint <b>4</b>", list);
        Assert.Equal(["Voorbeeld Bakker", "Voorbeeld Markt"], Titles(list));
    }

    [Theory]
    [InlineData("/transacties")]
    [InlineData("/transacties/vragen")]
    [InlineData("/")]
    [InlineData("/transacties?toon=te-doen")]
    [InlineData("/transacties/eigen-rekeningen")]
    [InlineData("/transacties/regels")]
    public async Task No_link_to_the_old_list_is_left(string page)
    {
        Import(Shop("Voorbeeld Bakker", 2, 2));
        var browser = await SignedIn();

        Assert.DoesNotContain("vragen/lijst", await Get(browser, page));
    }

    [Fact]
    public async Task With_the_keyboard_only_Space_on_a_row_ticks_it_and_Enter_opens_it()
    {
        Serve();
        AddLine("Household", "Food");
        Import([.. Shop("Voorbeeld Bakker", 2, 2), .. Shop("Voorbeeld Slager", 3, 1)]);
        await using var chrome = await Browse();

        await chrome.Text("document.querySelector('.duegroup > summary').focus()");
        await Press(chrome, " ");

        Assert.Equal("true|false|2 payments, € 20,00", await chrome.Text(
            "[document.querySelector('.duerow > .tickbox input').checked, document.querySelector('.duegroup').open, " +
            "document.querySelector('.sum strong').textContent].join('|')"));

        await Press(chrome, "Enter");
        await chrome.WaitFor("document.querySelector('.duegroup').open");
        Assert.Equal("2 payments, € 20,00", await chrome.Text("document.querySelector('.sum strong').textContent"));

        await chrome.Text("(tx => { tx.open = true; tx.querySelector('.bank summary').focus() })(document.querySelector('.duegroup .tx'))");
        await chrome.Text("document.querySelector('.duegroup .bank').open = false");
        await Press(chrome, " ");

        await chrome.WaitFor("document.querySelector('.duegroup .bank').open");
        Assert.Equal("false", await chrome.Text("document.querySelector('.duegroup .tickrow > .tickbox input').checked && " +
            "!document.querySelector('.duerow > .tickbox input').checked"));
        Assert.Equal("2 payments, € 20,00", await chrome.Text("document.querySelector('.sum strong').textContent"));
    }

    [Fact]
    public async Task A_click_opens_a_row_without_a_tick_and_a_month_and_a_range_tick_their_rows_and_Cancel_clears_them()
    {
        Serve();
        AddLine("Household", "Food");
        Import([Row("01-11-2026", "1,00", Counter(2), "Voorbeeld Een"), Row("02-12-2026", "2,00", Counter(3), "Voorbeeld Twee"),
            Row("03-12-2026", "3,00", Counter(4), "Voorbeeld Drie"), Row("04-12-2026", "4,00", Counter(5), "Voorbeeld Vier")]);
        await using var chrome = await Browse();
        await Open_(chrome, "/transacties");
        Task<string> Sum() => chrome.Text(
            "document.querySelector('.savebar').hidden ? '' : document.querySelector('.sum strong').textContent");

        await chrome.Text("document.querySelector('.tx > summary strong').click()");
        Assert.Equal("true|", await chrome.Text("document.querySelector('.tx').open") + "|" + await Sum());

        await chrome.Text("document.querySelector('.monthhead .tickbox input').click()");
        Assert.Equal("3 payments, € 9,00", await Sum());
        await chrome.Text("document.querySelector('.cancel').click()");
        Assert.Equal("", await Sum());

        await chrome.Text("document.querySelectorAll('.tickrow > .tickbox input')[0].click()");
        await chrome.Text("document.querySelectorAll('.tickrow > .tickbox input')[3].dispatchEvent(" +
            "new MouseEvent('click', { bubbles: true, cancelable: true, shiftKey: true }))");
        Assert.Equal("4 payments, € 10,00", await Sum());

        Assert.Equal("true", await chrome.Text(
            "[...document.querySelectorAll('.tickrow > .tickbox')].every(tick => tick.offsetHeight >= 44 && tick.offsetWidth >= 44)"));
    }

    [Fact]
    public async Task The_payments_of_a_budget_line_have_ticks_and_the_page_of_the_line_says_what_changed()
    {
        var food = AddLine("Household", "Food");
        var other = AddLine("Household", "Other");
        Import(Shop("Voorbeeld Bakker", 2, 2));
        foreach (var payment in Store.Unplaced())
            Store.Place(payment.Id, new Placement.OnLines([(food, -10m)]), new PlacedBy.Person(User));
        var browser = await SignedIn();
        var page = $"/budget/regel/{food}";
        var shown = await Get(browser, page);
        var first = Regex.Match(shown, "name=\"Chosen\" value=\"([^\"]+)\"").Groups[1].Value;

        var saved = await Post(browser, page, Tick, ("line", $"{other}"), ("terug", page), ("Chosen", first));

        Assert.Contains("1 payment on Other.", saved);
        Assert.Contains("class=\"undo\"", saved);
        Assert.Equal([food, other], Store.Payments().Select(payment => payment.Parts[0].LineId!.Value).Order());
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

    private void ImportFrom(string number, string name, string owner, string[] rows)
    {
        Store.AddAccount(number, name, AccountKind.Personal, owner);
        var file = string.Join('\n', [Header, .. rows.Select(row => row.Replace(Joint, number, StringComparison.Ordinal))]);
        Store.Import(KnabCsv.Read(new StringReader(file)).Transactions, "made-up-2.csv", User);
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
        Post(browser, page, Tick, [("line", line), ("terug", Page), .. chosen.Select(value => ("Group", value)), .. fields]);

    private static List<string> Values(string html) =>
        Chosen().Matches(html).Select(match => match.Groups[1].Value).ToList();

    private static List<string> Titles(string html) =>
        Name().Matches(html).Select(match => match.Groups[1].Value).ToList();

    private static string Order(string page) => Regex.Match(page, "name=\"rij\" value=\"([0-9,]*)\"").Groups[1].Value;

    private static string Key(string page) => Regex.Match(page, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;

    private string _address = "";

    private void Serve()
    {
        _host.UseKestrel(0);
        _host.StartServer();
        var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _address = $"http://localhost:{new Uri(address).Port}";
    }

    private async Task<Tab> Browse()
    {
        var chrome = await shared.Browser.NewTab();
        await chrome.Send("Emulation.setFocusEmulationEnabled", new { enabled = true });
        await chrome.Send("Emulation.setDeviceMetricsOverride",
            new { width = 390, height = 800, deviceScaleFactor = 1, mobile = false });
        await chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden" });
        await chrome.WaitFor("document.querySelector('button[name=nep]') !== null && document.readyState === 'complete'");
        await chrome.Text("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor("location.pathname === '/' && document.readyState === 'complete'");
        await Open_(chrome, Page);
        return chrome;
    }

    private async Task Open_(Tab chrome, string path)
    {
        await chrome.Text("window.old = true");
        await chrome.Send("Page.navigate", new { url = _address + path });
        await chrome.WaitFor("window.old === undefined && document.readyState === 'complete'");
    }

    private static Task Click(Tab chrome, string name, bool shift = false) => chrome.Text(
        "[...document.querySelectorAll('.duerow')].find(e => e.querySelector('summary .nm').firstChild.textContent === " +
        string.Create(CultureInfo.InvariantCulture, $"'{name}').querySelector(':scope > .tickbox input').dispatchEvent(") +
        $"new MouseEvent('click', {{ bubbles: true, cancelable: true, shiftKey: {(shift ? "true" : "false")} }}))");

    private static async Task Type(Tab chrome, string text, bool focus = true)
    {
        if (focus)
            await chrome.Text("(input => { input.focus(); input.select() })(document.querySelector('.find input'))");
        await chrome.Send("Input.insertText", new { text });
    }

    private static Task<string> Hits(Tab chrome) =>
        chrome.Text("[...document.querySelectorAll('.hit')].map(e => e.textContent).join('|')");

    private static async Task Press(Tab chrome, string key)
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

    [GeneratedRegex("name=\"Group\" value=\"([^\"]+)\"")]
    private static partial Regex Chosen();

    [GeneratedRegex("<span class=\"nm\">([^<]+)<small>")]
    private static partial Regex Name();
}
