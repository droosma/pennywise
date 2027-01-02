using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class PartsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string QuestionsPage = "/transacties/vragen";
    private const string ImportPage = "/transacties/inlezen";
    private const string Bills = "NL00TEST0123456789";
    private const string Insurer = "NL00TEST0000000002";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private static readonly (string Name, decimal Amount)[] Package =
    [
        ("Building", 41.20m), ("Contents", 14.35m), ("Legal aid", 36.90m), ("Liability", 6.10m), ("Administration", 4.00m),
        ("Bicycle", 14.45m),
    ];

    private readonly TemporaryHost _host = new();
    private HttpClient _browser = null!;

    public PartsPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore Rules => _host.Services.GetRequiredService<RuleStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task A_package_is_said_once_and_the_twelve_payments_of_the_year_are_divided_with_one_press()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 12, "117,00");
        var latest = Latest();

        var opened = await Read(await browser.GetAsync(Page(latest)));

        Assert.Contains("What is in this bill?", opened);
        Assert.Contains("name=\"Every\" value=\"true\" checked=\"checked\" form=\"parts\"> Use this for every bill from 1 January 2026", opened);

        var saved = await Save(browser, latest, lines, every: true);

        Assert.Contains("is divided over 6 parts.", saved);
        Assert.Contains("Every bill from 1 January 2026 is divided in this way. Also divided now: 11 payments.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.All(Store.Payments(), payment => Assert.Equal(6, payment.Parts.Count));
        Assert.IsType<RuleTarget.Bill>(Assert.Single(Rules.All()).Target);

        await ImportMonths(browser, 13, 13, "117,00");

        Assert.Empty(Store.Unplaced());
    }

    [Theory]
    [InlineData(null, null, "Back to the payment")]
    [InlineData("/transacties/anders/1", "/transacties/anders/1", "Back to the payment")]
    [InlineData("/transacties/regels", "/transacties/regels", "Back to the rules")]
    [InlineData("/transacties/vragen", "/transacties/vragen", "Back to the questions")]
    [InlineData("/transacties/tijdlijn", "/transacties/tijdlijn", "Back to the timeline")]
    [InlineData("/transacties", "/transacties", "Back to the list")]
    [InlineData("/budget/regel/1", "/budget/regel/1", "Back to the budget line")]
    public async Task The_link_back_names_the_page_it_goes_to(string? back, string? address, string name)
    {
        var browser = await SignedIn();
        AddPackage();
        await ImportMonths(browser, 1, 1, "117,00");
        var query = back is null ? "" : $"?terug={Uri.EscapeDataString(back)}";

        var opened = await Read(await browser.GetAsync(Page(Latest()) + query));

        Assert.Contains($"<a href=\"{address ?? $"/transacties/anders/{Latest()}"}\">{name}</a>", opened);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_message_counts_each_other_bill_of_the_company_once(bool onOneLineBefore)
    {
        const string water = "NL00TEST0000000003";
        var browser = await SignedIn();
        var lines = AddPackage().Take(4).ToList();
        await ImportMonths(browser, 1, 3, "117,00");
        var bills = Store.Payments().OrderBy(payment => payment.Transaction.Date).Select(payment => payment.Id).ToList();
        if (onOneLineBefore)
        {
            foreach (var other in new[] { bills[0], bills[2] })
                Store.Place(other, new Placement.OnLines([(lines[0].Line, -117m)]), new PlacedBy.Person(User));
        }

        await Import(browser,
            $"{Bills};02-01-2026;EUR;Afschrijvingen;20,00;{water};Voorbeeld Water;Incasso;Water;;;W1",
            $"{Bills};02-02-2026;EUR;Afschrijvingen;20,00;{water};Voorbeeld Water;Incasso;Water;;;W2");
        Rules.Add(new Rule(0, water, null, null, null, false, new RuleTarget.Outside("water")), User);

        var saved = await Save(browser, bills[1], lines, every: true);

        Assert.Contains("Every bill from 1 January 2026 is divided in this way. Also divided now: 2 payments.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.All(Store.Payments().Where(payment => bills.Contains(payment.Id)), payment =>
            Assert.Equal(5, payment.Parts.Count));

        var again = await Save(browser, bills[1], lines, every: true);

        Assert.Contains("Every bill from 1 January 2026 is divided in this way.", again);
        Assert.DoesNotContain("Also divided now", again);
    }

    [Fact]
    public async Task The_message_does_not_count_a_bill_before_the_start_date()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 2, "117,00");
        await Save(browser, Latest(), lines, every: true);
        await ImportMonths(browser, 3, 4, "119,10");
        var bills = Store.Payments().OrderBy(payment => payment.Transaction.Date).Select(payment => payment.Id).ToList();
        Store.Place(bills[0], new Placement.OnLines([(lines[0].Line, -117m)]), new PlacedBy.Person(User));
        lines[0] = (lines[0].Line, 43.30m);

        var saved = await Save(browser, bills[2], lines, every: true);

        Assert.Contains("Every bill from 1 March 2026 is divided in this way. Also divided now: 1 payment.", saved);
        Assert.Equal(6, Store.Payments().Single(payment => payment.Id == bills[0]).Parts.Count);
    }

    [Fact]
    public async Task The_message_after_dividing_the_only_bill_of_the_company_has_no_count()
    {
        const string water = "NL00TEST0000000003";
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 1, "117,00");
        var only = Latest();
        await Import(browser, $"{Bills};02-01-2026;EUR;Afschrijvingen;20,00;{water};Voorbeeld Water;Incasso;Water;;;W1");
        Rules.Add(new Rule(0, water, null, null, null, false, new RuleTarget.Outside("water")), User);

        var saved = await Save(browser, only, lines, every: true);

        Assert.Contains("Every bill from 1 January 2026 is divided in this way.", saved);
        Assert.DoesNotContain("Also divided now", saved);
    }

    [Fact]
    public async Task A_bill_that_goes_up_gives_one_question_and_the_chosen_part_divides_all_bills_from_that_date()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 2, "117,00");
        await Save(browser, Latest(), lines, every: true);
        await ImportMonths(browser, 3, 5, "119,10");

        var asked = await Read(await browser.GetAsync(QuestionsPage));

        Assert.Single(Regex.Matches(asked, "Which part is it\\?"));
        Assert.Contains("This bill is € 2,10 higher since 1 March 2026. Which part is it?", asked);
        Assert.Contains("It is a new part", asked);
        Assert.Contains("To do</span> <span class=\"count\">3</span></a>", asked);
        Assert.DoesNotContain("There are no open questions.", asked);
        var first = Store.Payments().Single(payment => payment.Transaction.Date == new DateOnly(2026, 3, 1));
        var seen = string.Join(';', first.Parts);

        var answered = await Read(await TemporaryHost.Submit(browser, QuestionsPage,
            $"/transacties/rekening/{first.Id}?handler=Which", ("seen", seen), ("part", $"{lines[0].Line}")));

        Assert.Contains("Also divided now: 2 payments.", answered);
        Assert.DoesNotContain("Which part is it?", answered);
        Assert.Contains("To do</span></a>", answered);
        Assert.All(Store.Payments(), payment => Assert.DoesNotContain(payment.Parts, part => part.Unknown));
        Assert.Equal(
            [-41.20m, -41.20m, -43.30m, -43.30m, -43.30m],
            Store.Payments().OrderBy(payment => payment.Transaction.Date)
                .Select(payment => payment.Parts.Single(part => part.LineId == lines[0].Line).Amount));
    }

    [Fact]
    public async Task A_correction_of_the_first_bill_stays_ticked_and_divides_the_next_bill()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 1, "117,00");
        var first = Latest();
        await Save(browser, first, lines, every: true);

        var opened = await Read(await browser.GetAsync(Page(first)));

        Assert.Contains("checked=\"checked\" form=\"parts\"", opened);

        lines[0] = (lines[0].Line, 40.20m);
        lines[1] = (lines[1].Line, 15.35m);
        await Save(browser, first, lines, every: true);
        await ImportMonths(browser, 2, 2, "117,00");

        Assert.Equal(-40.20m, Store.Payments().Single(payment => payment.Id == Latest())
            .Parts.Single(part => part.LineId == lines[0].Line).Amount);
    }

    [Fact]
    public async Task A_bill_that_goes_down_after_it_went_up_is_not_called_higher()
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 100m);
        await ImportMonths(browser, 1, 1, "100,00");
        await ImportMonths(browser, 2, 2, "130,00");
        await Save(browser, Latest(), [(line, 130m)], every: true);
        await ImportMonths(browser, 3, 3, "120,00");

        var page = await Read(await browser.GetAsync(Page(Latest())));

        Assert.Contains("€ 10,00 too much", page);
        Assert.DoesNotContain("The bill went up", page);
    }

    [Fact]
    public async Task Parts_of_one_payment_name_the_date_of_that_payment_in_the_question()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 3, "117,00");
        lines[0] = (lines[0].Line, 39.20m);
        await Save(browser, Latest(), lines, every: false);

        var asked = await Read(await browser.GetAsync(QuestionsPage));

        Assert.Contains("€ 2,00 of this bill of 1 March 2026 is not divided yet. Which part is it?", asked);
    }

    [Theory]
    [InlineData("39,20", "€ 2,00 of this bill of 1 January 2026 is not divided yet. Which part is it?")]
    [InlineData("43,20", "The parts of this bill of 1 January 2026 are € 2,00 too much. Which part is it?")]
    public async Task A_bill_that_did_not_change_is_not_called_higher_or_lower(string building, string ask)
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 3, "117,00");
        lines[0] = (lines[0].Line, decimal.Parse(building, new System.Globalization.CultureInfo("nl-NL")));
        await Save(browser, Latest(), lines, every: true);

        var asked = await Read(await browser.GetAsync(QuestionsPage));

        Assert.Contains(ask, asked);
        Assert.DoesNotContain("This bill is", asked);
    }

    [Theory]
    [InlineData("100,00", true)]
    [InlineData("135,00", false)]
    public async Task The_rise_is_named_only_when_it_is_what_is_left(string typed, bool named)
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 100m);
        await ImportMonths(browser, 1, 1, "100,00");
        await ImportMonths(browser, 2, 2, "130,00");

        var page = await Read(await Press(browser, Latest(), "calculate", ("Lines", $"{line}"), ($"Amounts[{line}]", typed)));

        Assert.Equal(named, page.Contains("The bill went up on 1 February 2026. Which part is it?"));
    }

    [Fact]
    public async Task Parts_of_one_payment_stay_with_that_payment_and_the_tick_stays_off()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 3, "117,00");
        await Save(browser, Latest(), lines, every: true);
        await ImportMonths(browser, 4, 4, "117,00");
        var latest = Latest();
        lines[0] = (lines[0].Line, 40.20m);
        lines[1] = (lines[1].Line, 15.35m);
        await Save(browser, latest, lines, every: false);

        var opened = await Read(await browser.GetAsync(Page(latest)));

        Assert.Equal([(lines[0].Line, "40,20"), (lines[1].Line, "15,35")], Rows(opened).Take(2));
        Assert.Contains("name=\"Every\" value=\"true\" form=\"parts\">", opened);
    }

    [Fact]
    public async Task The_answer_for_parts_of_one_payment_changes_no_other_bill()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 3, "117,00");
        await Save(browser, Latest(), lines, every: true);
        await ImportMonths(browser, 4, 4, "117,00");
        var latest = Latest();
        await Save(browser, latest, [(lines[0].Line, 39.20m), .. lines.Skip(1)], every: false);
        var standing = string.Join('|', Rules.Bills().Where(parts => parts.From is not null).Select(parts => string.Join(';', parts.Parts)));
        var others = OtherThan(latest);

        await Read(await Which(browser, $"{lines[0].Line}"));

        Assert.Equal(-41.20m, Store.Payments().Single(payment => payment.Id == latest)
            .Parts.Single(part => part.LineId == lines[0].Line).Amount);
        Assert.Equal(others, OtherThan(latest));
        Assert.Equal(standing,
            string.Join('|', Rules.Bills().Where(parts => parts.From is not null).Select(parts => string.Join(';', parts.Parts))));
        await ImportMonths(browser, 5, 5, "117,00");
        Assert.Equal(-41.20m, Store.Payments().Single(payment => payment.Id == Latest())
            .Parts.Single(part => part.LineId == lines[0].Line).Amount);
    }

    [Fact]
    public async Task A_part_that_is_not_the_last_one_can_be_taken_out()
    {
        var browser = await SignedIn();
        var building = AddLine("Building", 41.20m);
        var contents = AddLine("Contents", 14.35m);
        await ImportMonths(browser, 1, 1, "55,55");

        var page = await Read(await Press(browser, Latest(), $"drop:{building}",
            ("Lines", $"{building}"), ($"Amounts[{building}]", "41,20"),
            ("Lines", $"{contents}"), ($"Amounts[{contents}]", "14,35")));

        Assert.Equal([(contents, "14,35")], Rows(page));
    }

    [Fact]
    public async Task A_bill_placed_on_lines_starts_with_those_lines_and_their_budget_amounts()
    {
        var browser = await SignedIn();
        var building = AddLine("Building", 41.20m);
        var contents = AddLine("Contents", 14.35m);
        AddLine("Bicycle", 14.45m);
        await ImportMonths(browser, 1, 1, "60,00");
        Place(Latest(), building, contents);

        var opened = await Read(await browser.GetAsync(Page(Latest())));

        Assert.Equal([(building, "41,20"), (contents, "14,35")], Rows(opened));
    }

    [Fact]
    public async Task A_new_bill_of_a_company_starts_with_the_lines_of_its_latest_placed_payment()
    {
        var browser = await SignedIn();
        var building = AddLine("Building", 41.20m);
        var contents = AddLine("Contents", 14.35m);
        var bicycle = AddLine("Bicycle", 14.45m);
        await ImportMonths(browser, 1, 1, "60,00");
        Place(Latest(), bicycle);
        await ImportMonths(browser, 2, 2, "60,00");
        Place(Latest(), building, contents);
        await ImportMonths(browser, 3, 3, "60,00");

        var opened = await Read(await browser.GetAsync(Page(Latest())));

        Assert.Equal([(building, "41,20"), (contents, "14,35")], Rows(opened));
    }

    [Fact]
    public async Task A_bill_that_matches_a_rule_starts_with_the_lines_of_the_rule()
    {
        var browser = await SignedIn();
        var building = AddLine("Building", 41.20m);
        var contents = AddLine("Contents", 14.35m);
        AddLine("Bicycle", 14.45m);
        await ImportMonths(browser, 1, 1, "60,00");
        Rules.Add(new Rule(0, Insurer, null, null, null, false, new RuleTarget.Lines([building, contents])), User);

        var opened = await Read(await browser.GetAsync(Page(Latest())));

        Assert.Equal([(building, "41,20"), (contents, "14,35")], Rows(opened));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-43,20")]
    public async Task The_budget_is_not_changed_to_a_missing_or_negative_amount(string typed)
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 41.20m);
        await ImportMonths(browser, 1, 2, "41,20");
        var before = Saved();

        var page = await Read(await Press(browser, Latest(), $"change:{line}",
            ("Lines", $"{line}"), ($"Amounts[{line}]", typed)));

        Assert.Contains("The budget is not changed: enter an amount of more than zero for this part.", page);
        Assert.Equal(41.20m, Assert.Single(Assert.Single(Budget.Lines()).Versions).Amount);
        Assert.Equal(before, Saved());
    }

    [Fact]
    public async Task A_transfer_between_own_accounts_has_no_parts()
    {
        const string savings = "NL00TEST0000000009";
        var browser = await SignedIn();
        var line = AddLine("Building", 41.20m);
        Store.AddAccount(savings, "Savings", AccountKind.Pot, "joint");
        await Import(browser, $"{Bills};01-01-2026;EUR;Afschrijvingen;41,20;{savings};Voorbeeld;Overboeking;To savings;;;T1");
        var payment = Latest();
        var before = Saved();
        const string refusal = "This payment is a transfer between your own accounts, so it has no parts.";

        var opened = await Read(await browser.GetAsync(Page(payment)));
        var pressed = await Read(await TemporaryHost.Submit(browser, "/transacties/regels", Page(payment),
            ("seen", string.Join(';', Store.Payments().Single().Parts)), ("do", "save"),
            ("Lines", $"{line}"), ($"Amounts[{line}]", "41,20")));

        Assert.Contains(refusal, opened);
        Assert.DoesNotContain("Save what is in it", opened);
        Assert.Contains(refusal, pressed);
        Assert.Equal(before, Saved());
    }

    [Fact]
    public async Task A_bill_that_goes_down_takes_the_difference_from_the_chosen_part()
    {
        var browser = await SignedIn();
        var lines = await ChangedBill(browser, "114,90");

        var asked = await Read(await browser.GetAsync(QuestionsPage));

        Assert.Contains("This bill is € 2,10 lower since 1 March 2026. Which part is it?", asked);

        await Read(await Which(browser, $"{lines[0].Line}"));

        Assert.Equal(-39.10m, Store.Payments().Single(payment => payment.Id == Latest())
            .Parts.Single(part => part.LineId == lines[0].Line).Amount);
        Assert.All(Store.Payments(), payment => Assert.DoesNotContain(payment.Parts, part => part.Unknown));
    }

    [Theory]
    [InlineData("119,10", null, "Nothing is saved. Choose which part it is.")]
    [InlineData("119,10", "999999", "Nothing is saved. Choose which part it is.")]
    [InlineData("113,00", "Administration", "Nothing is saved: the difference is more than")]
    [InlineData("111,00", "Administration", "Nothing is saved: the difference is more than")]
    public async Task A_part_that_cannot_take_the_difference_is_refused(string amount, string? chosen, string refusal)
    {
        var browser = await SignedIn();
        var lines = await ChangedBill(browser, amount);
        var part = Array.FindIndex(Package, known => known.Name == chosen) is var at and >= 0 ? $"{lines[at].Line}" : chosen;
        var before = Saved();

        var page = await Read(await Which(browser, part));

        Assert.Contains(refusal, page);
        Assert.Equal(before, Saved());
    }

    [Fact]
    public async Task A_question_that_changed_meanwhile_is_not_saved()
    {
        var browser = await SignedIn();
        var lines = await ChangedBill(browser, "119,10");
        var before = Saved();

        var page = await Read(await Which(browser, $"{lines[0].Line}", "something else"));

        Assert.Contains("Nothing is saved: this question changed in the meantime.", page);
        Assert.Equal(before, Saved());
    }

    [Fact]
    public async Task What_is_to_do_shows_a_changed_bill_with_its_difference()
    {
        var browser = await SignedIn();
        await ChangedBill(browser, "119,10");

        var list = await Read(await browser.GetAsync("/transacties?toon=te-doen"));

        Assert.Contains($"href=\"/transacties/rekening/{Latest()}?terug=%2Ftransacties%3Ftoon%3Dte-doen\"", list);
        Assert.Contains("<span class=\"n\">€ 2<small>,10</small></span>", list);
        Assert.DoesNotContain("Nothing is left to do.", list);
    }

    [Fact]
    public async Task A_search_that_finds_only_a_changed_bill_does_not_say_that_no_payment_is_shown()
    {
        var browser = await SignedIn();
        await ChangedBill(browser, "119,10");

        var list = await Read(await browser.GetAsync("/transacties?toon=te-doen&zoek=119%2C10"));

        Assert.Contains($"href=\"/transacties/rekening/{Latest()}?terug=", list);
        Assert.DoesNotContain("No payment is shown here.", list);
    }

    [Fact]
    public async Task A_new_part_gets_the_difference()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 2, "117,00");
        await Save(browser, Latest(), lines, every: true);
        await ImportMonths(browser, 3, 3, "119,10");
        var glass = AddLine("Glass", 3m);
        var latest = Latest();

        var response = await TemporaryHost.Submit(browser, QuestionsPage, $"/transacties/rekening/{latest}?handler=Which",
            ("seen", string.Join(';', Store.Payments().Single(payment => payment.Id == latest).Parts)), ("part", "new"));
        Assert.Contains("new=true", response.Headers.Location!.OriginalString);

        var page = await Read(await Press(browser, latest, "calculate",
            [.. Fields(lines), ("Add", $"{glass}"), ("New", "true")]));

        Assert.Contains($"name=\"Amounts[{glass}]\" value=\"2,10\"", page);
        Assert.Contains("<strong class=\"summary\">7 parts</strong>", page);
    }

    [Fact]
    public async Task A_single_invoice_for_two_persons_is_three_typed_parts_and_no_rule()
    {
        var browser = await SignedIn();
        var kim = AddLine("Excess Kim", 385m);
        var sam = AddLine("Excess Sam", 385m);
        var dentist = AddLine("Dentist", 100m);
        await ImportMonths(browser, 2, 2, "312,50");
        var payment = Latest();

        var opened = await Read(await browser.GetAsync(Page(payment)));

        Assert.DoesNotContain("checked=\"checked\" form=\"parts\"", opened);
        Assert.Contains("<h2>Add a part</h2>", opened);

        var saved = await Read(await Press(browser, payment, "save",
            ("Lines", $"{kim}"), ($"Amounts[{kim}]", "200,00"),
            ("Lines", $"{sam}"), ($"Amounts[{sam}]", "100,00"),
            ("Lines", $"{dentist}"), ($"Amounts[{dentist}]", "12,50")));

        Assert.Contains("is divided over 3 parts.", saved);
        Assert.Empty(Rules.All());
        Assert.Equal([-200m, -100m, -12.50m], Store.Payments().Single().Parts.Select(part => part.Amount));
    }

    [Fact]
    public async Task Taking_out_the_last_part_is_refused()
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 41.20m);
        await ImportMonths(browser, 1, 1, "41,20");
        var payment = Latest();

        var page = await Read(await Press(browser, payment, $"drop:{line}",
            ("Lines", $"{line}"), ($"Amounts[{line}]", "41,20")));

        Assert.Contains("A bill has at least one part. Add another part first, then take this one out.", page);
        Assert.Contains($"name=\"Amounts[{line}]\" value=\"41,20\"", page);
        Assert.Single(Store.Unplaced());
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("twelve")]
    public async Task A_part_without_an_amount_is_refused_and_nothing_is_saved(string typed)
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 41.20m);
        await ImportMonths(browser, 1, 1, "41,20");

        var page = await Read(await Press(browser, Latest(), "save", ("Lines", $"{line}"), ($"Amounts[{line}]", typed)));

        Assert.Contains("Enter an amount for each part", page);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_part_that_differs_from_the_budget_can_change_the_budget_from_the_date_of_the_bill()
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 41.20m);
        await ImportMonths(browser, 1, 2, "41,20");
        await ImportMonths(browser, 3, 4, "43,20");
        var payment = Latest();
        (string, string)[] fields = [("Lines", $"{line}"), ($"Amounts[{line}]", "43,20")];

        var page = await Read(await Press(browser, payment, "calculate", fields));

        Assert.Contains("€ 2,00 more than in the budget", page);
        Assert.Contains("Change the budget from 1 March 2026", page);

        var changed = await Read(await Press(browser, payment, $"change:{line}", fields));

        Assert.Contains("Saved in the budget: Building is € 43,20 from 1 March 2026.", changed);
        Assert.DoesNotContain("more than in the budget", changed);
        var budgeted = Budget.Lines().Single();
        Assert.Equal(41.20m, budgeted.On(new DateOnly(2026, 2, 1))!.Amount);
        Assert.Equal(43.20m, budgeted.On(new DateOnly(2026, 3, 1))!.Amount);
    }

    [Fact]
    public async Task The_parts_open_from_a_question_a_payment_and_a_rule()
    {
        var browser = await SignedIn();
        var lines = AddPackage();
        await ImportMonths(browser, 1, 1, "117,00");
        var payment = Latest();

        var question = await Read(await browser.GetAsync(QuestionsPage));

        Assert.Contains($"href=\"/transacties/rekening/{payment}?terug=%2Ftransacties%2Fvragen\">There is more in this bill</a>", question);

        await Save(browser, payment, lines, every: true);
        var placed = await Read(await browser.GetAsync($"/transacties/anders/{payment}"));
        var rules = await Read(await browser.GetAsync("/transacties/regels"));

        Assert.Contains($"href=\"/transacties/rekening/{payment}?terug=", placed);
        Assert.Contains($"href=\"/transacties/rekening/{payment}?terug=%2Ftransacties%2Fregels\">What is in this bill</a>", rules);
    }

    [Fact]
    public async Task A_payment_that_changed_meanwhile_is_not_saved()
    {
        var browser = await SignedIn();
        var line = AddLine("Building", 41.20m);
        await ImportMonths(browser, 1, 1, "41,20");
        var payment = Latest();

        var page = await Read(await TemporaryHost.Submit(browser, Page(payment), Page(payment),
            ("seen", "something else"), ("do", "save"), ("Lines", $"{line}"), ($"Amounts[{line}]", "41,20")));

        Assert.Contains("This payment was changed in the meantime, so nothing is saved.", page);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task Money_that_came_in_has_no_parts_and_an_unknown_payment_does_not_exist()
    {
        var browser = await SignedIn();
        AddLine("Building", 41.20m);
        await Import(browser, $"{Bills};01-01-2026;EUR;Bijschrijvingen;10,00;{Insurer};Voorbeeld;Overboeking;Back;;;R1");

        var page = await Read(await browser.GetAsync(Page(Latest())));

        Assert.Contains("Only a payment that went out has parts.", page);
        Assert.DoesNotContain("Save what is in it", page);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(Page(999))).StatusCode);
    }

    private async Task<List<(long Line, decimal Amount)>> ChangedBill(HttpClient browser, string amount)
    {
        var lines = AddPackage();
        await ImportMonths(browser, 1, 2, "117,00");
        await Save(browser, Latest(), lines, every: true);
        await ImportMonths(browser, 3, 3, amount);
        return lines;
    }

    private async Task<HttpResponseMessage> Which(HttpClient browser, string? part, string? seen = null)
    {
        var latest = Latest();
        return await TemporaryHost.Submit(browser, QuestionsPage, $"/transacties/rekening/{latest}?handler=Which",
            [("seen", seen ?? string.Join(';', Store.Payments().Single(payment => payment.Id == latest).Parts)),
                .. part is null ? Array.Empty<(string, string)>() : [("part", part)]]);
    }

    private string OtherThan(long id) => string.Join('|', Store.Payments()
        .Where(payment => payment.Id != id).Select(payment => $"{payment.Id}:{string.Join(';', payment.Parts)}"));

    private (string, int) Saved() =>
        (string.Join('|', Store.Payments().Select(payment => $"{payment.Id}:{string.Join(';', payment.Parts)}")),
            Rules.Bills().Count);

    private void Place(long payment, params long[] lines) => Store.Place(payment,
        new Placement.OnLines(lines.Select(line => (line, -60m / lines.Length)).ToList()), new PlacedBy.Person(User));

    private static List<(long Line, string Amount)> Rows(string page) =>
        Regex.Matches(page, "name=\"Lines\" value=\"(\\d+)\"><input[^>]*?name=\"Amounts\\[\\1\\]\" value=\"([^\"]*)\"")
            .Select(row => (long.Parse(row.Groups[1].Value), row.Groups[2].Value))
            .ToList();

    private static string Page(long payment) => $"/transacties/rekening/{payment}";

    private long Latest() => Store.Payments().OrderBy(payment => payment.Transaction.Date).Last().Id;

    private List<(long Line, decimal Amount)> AddPackage() =>
        Package.Select(part => (AddLine(part.Name, part.Amount), part.Amount)).ToList();

    private long AddLine(string name, decimal amount) => Budget.AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private static (string Name, string Value)[] Fields(List<(long Line, decimal Amount)> lines) =>
        lines.SelectMany(part => new[]
        {
            ("Lines", $"{part.Line}"),
            ($"Amounts[{part.Line}]", part.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',')),
        }).ToArray();

    private async Task<HttpResponseMessage> Press(
        HttpClient browser, long payment, string press, params (string Name, string Value)[] fields) =>
        await TemporaryHost.Submit(browser, Page(payment), Page(payment),
            [("seen", string.Join(';', Store.Payments().Single(known => known.Id == payment).Parts)), ("do", press), .. fields]);

    private async Task<string> Save(HttpClient browser, long payment, List<(long Line, decimal Amount)> lines, bool every) =>
        await Read(await Press(browser, payment, "save",
            [.. Fields(lines), .. every ? new[] { ("Every", "true") } : []]));

    private async Task ImportMonths(HttpClient browser, int first, int last, string amount) =>
        await Import(browser, [.. Enumerable.Range(first, last - first + 1).Select(month =>
            $"{Bills};01-{(month - 1) % 12 + 1:00}-{2026 + (month - 1) / 12};EUR;Afschrijvingen;{amount};{Insurer};Voorbeeld Insurer;" +
            $"Incasso;Package;;;P{month}")]);

    private async Task<HttpClient> SignedIn()
    {
        var browser = _browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        return browser;
    }

    private static async Task Import(HttpClient browser, params string[] rows)
    {
        var response = await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<string> Read(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Redirect)
            return await Read(await _browser.GetAsync(response.Headers.Location));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}
