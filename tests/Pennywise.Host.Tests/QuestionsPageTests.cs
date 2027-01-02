using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class QuestionsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/vragen";
    private const string ImportPage = "/transacties/inlezen";
    private const string Bills = "NL00TEST0123456789";
    private const string Water = "NL00TEST0000000003";
    private const string Town = "NL00TEST0000000005";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public QuestionsPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore RuleStore => _host.Services.GetRequiredService<RuleStore>();

    [Fact]
    public async Task Twelve_monthly_payments_are_one_question_and_one_answer_with_a_rule_places_them_all()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, [.. Enumerable.Range(1, 12).Select(month => Row($"W{month}", $"01-{month:00}-2026", "20,00", Water))]);

        var asked = await Read(await browser.GetAsync(Page));

        Assert.Contains("<span class=\"n\">€ 240<small>,00</small></span>", asked);
        Assert.Contains("12 payments of € 20,00", asked);
        Assert.Contains("<summary>Show the 12 payments</summary>", asked);
        Assert.Contains("To do</span> <span class=\"count\">12</span></a>", asked);
        Assert.Contains($"From now on: money you pay to account {Water}", asked);

        var saved = await Answer(browser, Ids(), ("Lines", $"{line}"), ("Always", "true"));

        Assert.Contains("Saved: Voorbeeld Water, 12 payments on Wonen · Water", saved);
        Assert.Contains("goes to Wonen · Water.", saved);
        Assert.Contains("There are no open questions.", saved);
        Assert.Contains("To do</span></a>", saved);
        Assert.Empty(Store.Unplaced());

        await Import(browser, Row("W13", "01-01-2027", "20,00", Water));

        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task An_answer_without_a_rule_places_only_these_payments_and_the_next_import_asks_again()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", Water), Row("T1", "02-11-2026", "5,00", Town));
        var water = Store.Unplaced().Where(row => row.Transaction.Reference == "W1").Select(row => row.Id).ToList();

        var saved = await Answer(browser, water, ("Lines", $"{line}"));

        Assert.Contains("To do</span> <span class=\"count\">1</span></a>", saved);
        Assert.Empty(RuleStore.All());

        await Import(browser, Row("W2", "01-12-2026", "20,00", Water));

        Assert.Contains("To do</span> <span class=\"count\">2</span></a>", await Read(await browser.GetAsync(Page)));
    }

    [Fact]
    public async Task Seven_ticked_lines_are_saved_with_one_press_and_the_parts_add_up_to_the_cent()
    {
        var browser = await SignedIn();
        var lines = Enumerable.Range(1, 7).Select(number => AddLine($"Tax {number}", 100m)).ToList();
        await Import(browser, Row("T1", "02-12-2026", "100,00", Town));

        var saved = await Answer(browser, Ids(), [.. lines.Select(line => ("Lines", $"{line}"))]);

        Assert.Contains("Saved: Voorbeeld Water, 1 payment on 7 lines", saved);
        Assert.Contains("<summary>Split</summary>", saved);
        Assert.Contains(">Change the split</a>", saved);
        Assert.Contains(">Undo</button>", saved);
        var parts = Assert.Single(Store.Payments()).Parts;
        Assert.Equal(7, parts.Count);
        Assert.Equal(-100m, parts.Sum(part => part.Amount));
    }

    [Theory]
    [InlineData("Lines", null)]
    [InlineData("Account", "transfer")]
    [InlineData("Reason", "outside")]
    public async Task What_somebody_clearly_means_is_enough_without_a_chosen_kind(string field, string? kind)
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));
        var savings = Store.AddAccount("1000001", "Sparen", AccountKind.Pot, "joint");
        var value = field switch { "Lines" => $"{line}", "Account" => $"{savings}", _ => "cadeau" };

        await Answer(browser, Ids(), (field, value));

        var part = Assert.Single(Assert.Single(Store.Payments()).Parts);
        Assert.Equal(kind == "transfer" ? savings : null, part.OtherAccountId);
        Assert.Equal(kind == "outside" ? "cadeau" : null, part.Reason);
        Assert.Equal(kind is null ? line : null, part.LineId);
    }

    [Fact]
    public async Task A_line_and_a_reason_are_asked_about_and_both_stay()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var asked = await Answer(browser, Ids(), ("Lines", $"{line}"), ("Reason", "cadeau"));

        Assert.Contains("You filled in budget lines and a reason. Choose which one it is.", asked);
        Assert.Contains("Choose one kind of payment to save this", asked);
        Assert.Contains($"name=\"Lines\" value=\"{line}\" checked=\"checked\"", asked);
        Assert.Contains("name=\"Reason\" value=\"cadeau\"", asked);
        Assert.Contains("value=\"else\" checked=\"checked\"", asked);
        Assert.Single(Store.Unplaced());

        await Answer(browser, Ids(), ("Other", "else"), ("Reason", "cadeau"));

        Assert.Equal("cadeau", Assert.Single(Assert.Single(Store.Payments()).Parts).Reason);
    }

    [Theory]
    [InlineData("else", "Lines", "Enter a reason why this is outside the budget.")]
    [InlineData("transfer", "Lines", "Choose the own account of this transfer.")]
    [InlineData("Paid back to us", "Lines", "You filled in budget lines and a reason. Choose which one it is.")]
    public async Task A_chosen_kind_with_a_missing_value_is_asked_about_and_not_replaced(
        string kind, string filled, string message)
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var asked = await Answer(browser, Ids(), ("Other", kind), (filled, $"{line}"),
            ("Always", "true"));

        Assert.Contains(message, asked);
        Assert.Contains($"value=\"{kind}\" checked=\"checked\"", asked);
        Assert.Single(Store.Unplaced());
        Assert.Empty(RuleStore.All());
    }

    [Fact]
    public async Task A_split_that_does_not_add_up_is_refused_with_the_difference()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        var waste = AddLine("Afvalstoffenheffing", 100m);
        await Import(browser, Row("T1", "02-12-2026", "660,00", Town));
        var ids = Ids();
        (string, string)[] chosen =
            [("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Lines", $"{waste}")];

        var refused = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "330,00"), ($"Parts[{sewer}]", "220,00"), ($"Parts[{waste}]", "109,99")]);

        Assert.Contains("<p>The parts add up to € 659,99.</p>\n<p>That is € 0,01 too little, so nothing is saved.</p>", refused);
        Assert.Contains($"name=\"Parts[{waste}]\" value=\"109,99\"", refused);
        Assert.Contains("Make the parts add up to save this", refused);
        Assert.Contains("Save this split</button>", refused);
        Assert.Single(Store.Unplaced());

        var unreadable = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "veel"), ($"Parts[{sewer}]", "220,00"), ($"Parts[{waste}]", "110,00")]);

        Assert.Contains("Enter an amount for each budget line", unreadable);

        var negative = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "-330,00"), ($"Parts[{sewer}]", "880,00"), ($"Parts[{waste}]", "110,00")]);

        Assert.Contains("Enter an amount for each budget line", negative);
        Assert.Single(Store.Unplaced());

        var saved = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "340,00"), ($"Parts[{sewer}]", "220,00"), ($"Parts[{waste}]", "100,00")]);

        Assert.Contains("Saved: Voorbeeld Water, 1 payment on 3 lines", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Equal($"T1 {property} -34000,T1 {sewer} -22000,T1 {waste} -10000", Allocations());
    }

    [Fact]
    public async Task Change_the_split_saves_new_amounts_and_undo_still_takes_the_answer_back()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        await Import(browser, Row("T1", "02-11-2026", "250,00", Town, "NL00ZZZ000000000000"), Row("T2", "02-12-2026", "500,00", Town, "NL00ZZZ000000000000"));
        var saved = await Answer(browser, Ids(), ("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Always", "true"));
        var key = Key(saved);

        var opened = await Read(await browser.GetAsync($"{Page}?split={key}"));

        Assert.Contains($"name=\"Parts[{property}]\" value=\"300,00\"", opened);
        Assert.Contains("Save this split</button>", opened);
        Assert.DoesNotContain(">Save</button>", opened);

        var refused = await Post(browser, $"{Page}?handler=Split&key={key}", ("Lines", $"{property}"),
            ("Lines", $"{sewer}"), ($"Parts[{property}]", "400,00"), ($"Parts[{sewer}]", "99,99"));

        Assert.Contains("That is € 0,01 too little, so nothing is saved.", refused);

        var changed = await Post(browser, $"{Page}?handler=Split&key={key}", ("Lines", $"{property}"),
            ("Lines", $"{sewer}"), ($"Parts[{property}]", "400,00"), ($"Parts[{sewer}]", "100,00"));

        Assert.Contains("Saved: Voorbeeld Water, 2 payments on 2 lines", changed);
        Assert.Equal(
            $"T1 {property} -20000,T1 {sewer} -5000,T2 {property} -40000,T2 {sewer} -10000", Allocations());

        var undone = await Post(browser, $"{Page}?handler=Undo", ("key", key));

        Assert.Contains("Undone: 2 payments are questions again. The rule of this answer is gone.", undone);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Empty(RuleStore.All());
    }

    [Fact]
    public async Task Change_the_split_is_refused_when_somebody_changed_the_payment_after_the_answer()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        await Import(browser, Row("T1", "02-12-2026", "500,00", Town));
        var saved = await Answer(browser, Ids(), ("Lines", $"{property}"), ("Lines", $"{sewer}"));
        var key = Key(saved);
        var seen = Store.Payments();
        Store.Place(Assert.Single(seen).Id, new Placement.Outside("feest"), new PlacedBy.Person(User));

        var opened = await Read(await browser.GetAsync($"{Page}?split={key}"));
        var refused = await Post(browser, $"{Page}?handler=Split&key={key}", ("Lines", $"{property}"),
            ("Lines", $"{sewer}"), ($"Parts[{property}]", "400,00"), ($"Parts[{sewer}]", "100,00"));

        Assert.Contains("Somebody changed a payment of this answer after it. Nothing is changed.", opened);
        Assert.DoesNotContain("Save this split</button>", opened);
        Assert.Contains("Somebody changed a payment of this answer after it. Nothing is changed.", refused);
        Assert.False(Store.PlaceAgain(seen, [(seen[0].Id, new Placement.Outside("cadeau"))], User));
        Assert.Equal("feest", Assert.Single(Assert.Single(Store.Payments()).Parts).Reason);
    }

    [Fact]
    public async Task An_answer_that_is_no_longer_kept_can_not_be_changed_or_undone()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        await Import(browser, Row("T1", "02-12-2026", "500,00", Town));
        await Answer(browser, Ids(), ("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Always", "true"));
        var before = Allocations();

        var split = await Post(browser, $"{Page}?handler=Split&key=0123abcd", ("Lines", $"{property}"),
            ("Lines", $"{sewer}"), ($"Parts[{property}]", "400,00"), ($"Parts[{sewer}]", "100,00"));
        var undone = await Post(browser, $"{Page}?handler=Undo", ("key", "0123abcd"));

        Assert.Contains("This answer can no longer be changed here. Nothing is changed.", split);
        Assert.Contains("This answer can no longer be undone here. Nothing is changed.", undone);
        Assert.Equal(before, Allocations());
        Assert.Single(RuleStore.All());
    }

    [Fact]
    public async Task Undo_also_puts_back_what_the_rule_placed_and_removes_the_rule()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser,
            [
                Row("W0", "01-12-2026", "20,00", Water),
                .. Enumerable.Range(1, 11).Select(number => Row($"W{number}", "01-11-2026", "20,00", Water, "NL00ZZZ000000000000")),
            ]);
        var first = Store.Unplaced().Where(row => row.Transaction.Reference == "W0").Select(row => row.Id).ToList();
        var saved = await Answer(browser, first, ("Lines", $"{line}"), ("Always", "true"));
        Assert.Contains("Also placed at once from other open questions: 11 payments.", saved);

        var undone = await Post(browser, $"{Page}?handler=Undo", ("key", Key(saved)));

        Assert.Contains("Undone: 12 payments are questions again. The rule of this answer is gone.", undone);
        Assert.Equal(12, Store.Unplaced().Count);
        Assert.Empty(RuleStore.All());
    }

    [Fact]
    public async Task Undo_also_counts_what_the_rule_placed_after_the_answer()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        await Import(browser, Row("T1", "02-11-2026", "500,00", Town));
        var saved = await Answer(browser, Ids(), ("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Always", "true"));
        await Import(browser, Row("T2", "02-12-2026", "500,00", Town));
        Assert.Empty(Store.Unplaced());

        var undone = await Post(browser, $"{Page}?handler=Undo", ("key", Key(saved)));

        Assert.Contains("Undone: 2 payments are questions again.", undone);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task Undo_restores_the_rule_that_the_answer_replaced()
    {
        var browser = await SignedIn();
        var old = AddLine("Oud water", 20m);
        var current = AddLine("Water", 20m);
        var oldRule = RuleStore.Add(new Rule(0, Water, null, null, null, false, new RuleTarget.Lines([old])), User);
        await Import(browser, Row("W0", "01-12-2025", "20,00", Water));
        Assert.Equal($"W0 {old} -2000", Allocations());
        _host.Services.GetRequiredService<BudgetStore>().StopLine(old, new DateOnly(2026, 1, 1), User);
        await Import(browser, Row("W1", "01-12-2026", "20,00", Water));
        var saved = await Answer(browser, Ids(), ("Lines", $"{current}"), ("Always", "true"));

        var undone = await Post(browser, $"{Page}?handler=Undo", ("key", Key(saved)));

        Assert.Contains("The earlier rule is back.", undone);
        var rule = Assert.Single(RuleStore.All());
        Assert.Equal(oldRule, rule.Id);
        Assert.Equal(new RuleTarget.Lines([old]), rule.Target);
        Assert.Single(Store.Unplaced());
        Assert.Equal($"W0 {old} -2000", Allocations());
    }

    [Fact]
    public async Task Undo_is_refused_when_somebody_changed_a_payment_after_the_answer()
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));
        var saved = await Answer(browser, Ids(), ("Reason", "cadeau"));
        Store.Place(Assert.Single(Store.Payments()).Id, new Placement.Outside("feest"), new PlacedBy.Person(User));

        var refused = await Post(browser, $"{Page}?handler=Undo", ("key", Key(saved)));

        Assert.Contains("Not undone: somebody changed a payment of this answer after it. Nothing is changed.", refused);
        Assert.Equal("feest", Assert.Single(Assert.Single(Store.Payments()).Parts).Reason);
    }

    [Fact]
    public async Task After_saving_the_message_is_above_the_next_question_with_the_largest_total()
    {
        var browser = await SignedIn();
        await Import(browser,
            [.. Enumerable.Range(1, 10).Select(number =>
                Row($"T{number}", "02-12-2026", $"{110 - number},00", $"NL00TEST00000001{number:00}"))]);
        var third = Store.Unplaced().Where(row => row.Transaction.Reference == "T3").Select(row => row.Id).ToList();

        var page = await Answer(browser, third, ("Reason", "cadeau"));

        var message = page.IndexOf("id=\"saved\"", StringComparison.Ordinal);
        var next = page.IndexOf("class=\"paidfor\"", StringComparison.Ordinal);
        Assert.True(message >= 0 && message < next);
        Assert.Contains("€ 109<small>,00</small>", page[next..]);
    }

    [Fact]
    public async Task A_changed_split_divides_the_other_payments_in_the_same_proportion_and_the_rule_keeps_all_lines()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        var waste = AddLine("Afvalstoffenheffing", 100m);
        await Import(browser, Row("T1", "02-11-2026", "330,00", Town, "NL00ZZZ000000000000"), Row("T2", "02-12-2026", "660,00", Town, "NL00ZZZ000000000000"));

        var saved = await Answer(browser, Ids(), ("Lines", $"{property}"), ("Lines", $"{sewer}"),
            ("Lines", $"{waste}"), ($"Parts[{property}]", "340,00"), ($"Parts[{sewer}]", "220,00"),
            ($"Parts[{waste}]", "100,00"), ("Always", "true"));

        Assert.Contains("Saved: Voorbeeld Water, 2 payments on 3 lines", saved);
        Assert.DoesNotContain("Note:", saved);
        Assert.Equal(
            $"T1 {property} -17000,T1 {sewer} -11000,T1 {waste} -5000," +
            $"T2 {property} -34000,T2 {sewer} -22000,T2 {waste} -10000",
            Allocations());
        Assert.Equal(new RuleTarget.Lines([property, sewer, waste]), Assert.Single(RuleStore.All()).Target);
    }

    [Fact]
    public async Task An_unchanged_split_follows_the_budget_at_the_date_of_each_payment()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        var waste = AddLine("Afvalstoffenheffing", 100m);
        _host.Services.GetRequiredService<BudgetStore>().ChangeAmount(
            property, new AmountVersion(600m, Rhythm.EveryMonths(12), new DateOnly(2026, 12, 1)), null, User);
        await Import(browser, Row("T1", "02-11-2026", "660,00", Town, "NL00ZZZ000000000000"), Row("T2", "02-12-2026", "900,00", Town, "NL00ZZZ000000000000"));
        var ids = Ids();
        (string, string)[] chosen =
            [("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Lines", $"{waste}")];

        var saved = await Answer(browser, ids, chosen);
        var split = await Read(await browser.GetAsync($"{Page}?split={Key(saved)}"));

        Assert.Contains("each other payment follows the budget on its own date.", split);
        Assert.Contains($"name=\"Parts[{property}]\" value=\"600,00\"", split);

        Assert.Equal(
            $"T1 {property} -33000,T1 {sewer} -22000,T1 {waste} -11000," +
            $"T2 {property} -60000,T2 {sewer} -20000,T2 {waste} -10000",
            Allocations());
    }

    [Fact]
    public async Task A_rule_that_another_rule_contradicts_warns_that_the_payment_will_be_asked_again()
    {
        var browser = await SignedIn();
        var old = AddLine("Oud water", 20m);
        var current = AddLine("Water", 20m);
        RuleStore.Add(new Rule(0, null, null, null, "Voorbeeld", false, new RuleTarget.Lines([old])), User);
        _host.Services.GetRequiredService<BudgetStore>().StopLine(old, new DateOnly(2026, 1, 1), User);
        await Import(browser, Row("W1", "01-12-2026", "20,00", Water));

        var saved = await Answer(browser, Ids(), ("Lines", $"{current}"), ("Always", "true"));

        Assert.Contains("Note: another rule says something else. Pennywise asks this again next time.", saved);

        await Import(browser, Row("W2", "02-12-2026", "20,00", Water));

        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_new_rule_also_places_the_other_open_questions_that_it_matches()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", Water), Row("W2", "01-12-2026", "20,00", Water, "NL00ZZZ000000000000"));
        Assert.Contains("To do</span> <span class=\"count\">2</span></a>", await Read(await browser.GetAsync(Page)));
        var first = Store.Unplaced().Where(row => row.Transaction.Reference == "W1").Select(row => row.Id).ToList();

        var saved = await Answer(browser, first, ("Lines", $"{line}"), ("Always", "true"));

        Assert.Contains("Saved: Voorbeeld Water, 1 payment on Wonen · Water", saved);
        Assert.Contains("Also placed at once from other open questions: 1 payment.", saved);
        Assert.Matches(
            "<p class=\"muted\">A rule is made for payments like this\\.</p>\\s*<details>\\s*<summary>The rule</summary>\\s*" +
            $"<p class=\"muted\">From now on: money you pay to account {Water}[^<]*goes to Wonen · Water\\.</p>\\s*</details>\\s*" +
            "<p class=\"muted\">Also placed at once from other open questions: 1 payment\\.</p>", saved);
        Assert.Contains("There are no open questions.", saved);
        Assert.Contains("To do</span></a>", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task The_second_person_to_answer_sees_that_it_was_answered()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        await Import(first, Row("T1", "02-12-2026", "5,00", Town));
        var ids = Ids();

        await Answer(first, ids, ("Other", "else"), ("Reason", "cadeau"));
        var page = await Answer(second, ids, ("Other", "else"), ("Reason", "iets anders"), ("Always", "true"));

        Assert.Contains("This question is already answered. Nothing is saved.", page);
        Assert.Empty(RuleStore.All());
    }

    [Fact]
    public async Task A_new_rule_replaces_an_older_one_that_could_not_place_the_payment()
    {
        var browser = await SignedIn();
        var old = AddLine("Oud water", 20m);
        var current = AddLine("Water", 20m);
        var oldRule = RuleStore.Add(new Rule(0, Water, null, null, null, false, new RuleTarget.Lines([old])), User);
        _host.Services.GetRequiredService<BudgetStore>().StopLine(old, new DateOnly(2026, 1, 1), User);
        await Import(browser, Row("W0", "01-12-2025", "20,00", Water), Row("W1", "01-12-2026", "20,00", Water));
        Assert.Equal($"W0 {old} -2000", Allocations());

        var saved = await Answer(browser, Ids(), ("Lines", $"{current}"), ("Always", "true"));

        Assert.Contains("This replaces an earlier rule", saved);
        Assert.DoesNotContain("Note:", saved);
        Assert.Equal(new RuleTarget.Lines([current]), Assert.Single(RuleStore.All()).Target);
        Assert.Equal($"W0 {old} -2000,W1 {current} -2000", Allocations());
        Assert.NotEqual(oldRule, Assert.Single(RuleStore.All()).Id);
        Assert.Equal(oldRule, Scalar("SELECT placed_by_rule FROM allocation WHERE line_id = $line", ("$line", old)));
    }

    [Fact]
    public async Task A_transfer_answer_places_the_payment_on_the_other_account()
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));
        var savings = Store.AddAccount("1000001", "Sparen", AccountKind.Pot, "joint");

        var saved = await Answer(browser, Ids(), ("Other", "transfer"), ("Account", $"{savings}"), ("Always", "true"));

        Assert.Contains("counts as a transfer between own accounts (Sparen).", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Theory]
    [InlineData("Lines", "999", "Choose at least one budget line.")]
    [InlineData("Other", "transfer", "Choose the own account of this transfer.")]
    [InlineData("Other", "else", "Enter a reason")]
    [InlineData("Other", "", "Choose a budget line, or why it is not in the budget.")]
    public async Task An_incomplete_answer_says_what_is_missing(string field, string value, string message)
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var page = await Answer(browser, Ids(), (field, value));

        Assert.Contains(message, page);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_question_with_more_than_a_thousand_payments_can_be_answered()
    {
        var browser = await SignedIn();
        await Import(browser, [.. Enumerable.Range(1, 1100).Select(number => Row($"T{number}", "02-12-2026", "1,00", Town))]);

        var page = await Answer(browser, Ids(), ("Other", "else"), ("Reason", "cadeau"));

        Assert.Contains("Saved: Voorbeeld Water, 1100 payments outside the budget (cadeau)", page);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task An_expired_form_says_to_try_again()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("The page had expired", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    [Fact]
    public async Task A_line_that_fits_is_on_top_with_its_reason_and_one_press_saves_it()
    {
        var browser = await SignedIn();
        var line = AddLine("<b>Water</b>", 20m);
        await Import(browser, Row("T1", "02-12-2026", "20,00", Town));

        var response = await browser.GetStringAsync(Page);
        var asked = WebUtility.HtmlDecode(response);

        Assert.DoesNotContain("<b>Water</b>", response);
        Assert.Contains("<h2>Fits best</h2>", asked);
        Assert.Contains("<small class=\"where muted\">Wonen · same amount</small>", asked);
        Assert.Contains($"name=\"Pick\" value=\"{line}\"", asked);
        Assert.Contains("<span><b>Water</b></span><small class=\"where muted\">Wonen · same amount</small>", asked);
        Assert.Contains("Save and next</button>", asked);

        await Answer(browser, Ids(), ("Pick", $"{line}"));

        Assert.Equal(line, Assert.Single(Assert.Single(Store.Payments()).Parts).LineId);
    }

    [Fact]
    public async Task Money_that_comes_in_asks_which_cost_it_pays_back_and_says_what_it_lowered()
    {
        var browser = await SignedIn();
        var line = AddLine("Power and gas", 2400m);
        await Import(browser, [.. Enumerable.Range(1, 4).Select(month =>
            Row($"P{month}", $"01-{month:00}-2026", "40,00", Town)
                .Replace("Afschrijvingen", "Bijschrijvingen").Replace("Termijn", "Power at home"))]);

        var asked = await Read(await browser.GetAsync(Page));

        Assert.Contains("<h2>Which cost does this pay back?</h2>", asked);
        Assert.Contains("<small class=\"where muted\">Wonen · pays a part of this cost</small>", asked);

        var saved = await Answer(browser, Ids(), ("Lines", $"{line}"));

        Assert.Contains("Saved: 4 payments lower the cost of Power and gas", saved);
    }

    [Fact]
    public async Task Money_that_goes_out_does_not_ask_which_cost_it_pays_back()
    {
        var browser = await SignedIn();
        AddLine("Water", 20m);
        await Import(browser, Row("T1", "02-12-2026", "20,00", Town));

        Assert.DoesNotContain("pay back", await Read(await browser.GetAsync(Page)));
    }

    [Fact]
    public async Task Without_a_fit_there_is_no_heading_and_the_search_is_there()
    {
        var browser = await SignedIn();
        AddLine("Water", 20m);
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var asked = await Read(await browser.GetAsync(Page));

        Assert.DoesNotContain("Fits best", asked);
        Assert.Contains("class=\"find\"", asked);
    }

    [Fact]
    public async Task The_line_of_the_same_party_is_offered_first_the_next_time()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 900m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", Water));
        await Answer(browser, Ids(), ("Lines", $"{line}"));
        await Import(browser, Row("W2", "01-12-2026", "25,00", Water));

        var asked = await Read(await browser.GetAsync(Page));

        Assert.Contains("Wonen · chosen last time", asked);
    }

    [Fact]
    public async Task A_line_with_parts_is_one_choice_that_saves_all_its_parts()
    {
        var browser = await SignedIn();
        var parts = new[] { AddLine("Local taxes", 300m, "Property"), AddLine("Local taxes", 200m, "Sewer") };
        await Import(browser, Row("T1", "02-12-2026", "500,00", Town));

        var asked = await Read(await browser.GetAsync(Page));
        await Answer(browser, Ids(), ("Whole", string.Join(',', parts)));

        Assert.Contains("data-name=\"Local taxes, all 2 parts\"", asked);
        Assert.Equal(parts, Assert.Single(Store.Payments()).Parts.Select(part => part.LineId!.Value).Order());
    }

    [Theory]
    [InlineData(1, "", false)]
    [InlineData(2, "", true)]
    [InlineData(1, "NL00ZZZ000000000000", true)]
    public async Task Doing_it_by_itself_is_on_for_more_payments_or_a_creditor(int payments, string creditor, bool on)
    {
        var browser = await SignedIn();
        await Import(browser,
            [.. Enumerable.Range(1, payments).Select(number => Row($"W{number}", "01-12-2026", "20,00", Water, creditor))]);

        var asked = await Read(await browser.GetAsync(Page));

        Assert.Equal(on, asked.Contains("name=\"Always\" value=\"true\" checked=\"checked\""));
        Assert.Contains("Do this by itself next time", asked);
    }

    [Fact]
    public async Task A_reason_chip_and_a_typed_reason_are_asked_about_and_neither_is_dropped()
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var asked = await Answer(browser, Ids(), ("Other", "Holiday or day out"), ("Other", "else"), ("Reason", "cadeau"));

        Assert.Contains("You filled in more than one reason. Choose which one it is.", asked);
        Assert.Contains("name=\"Reason\" value=\"cadeau\"", asked);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task The_largest_total_is_asked_first_and_skip_puts_it_at_the_end()
    {
        var browser = await SignedIn();
        await Import(browser, Row("W1", "01-12-2026", "20,00", Water), Row("T1", "02-12-2026", "50,00", Town));
        var town = Store.Unplaced().Single(row => row.Transaction.Reference == "T1").Id;
        var water = Store.Unplaced().Single(row => row.Transaction.Reference == "W1").Id;

        var first = await Read(await browser.GetAsync(Page));
        var skipped = await Read(await browser.GetAsync($"{Page}?later={town}"));
        var list = await Read(await browser.GetAsync("/transacties?toon=te-doen"));

        Assert.Contains($"name=\"ids\" value=\"{town}\"", first);
        Assert.Contains($"href=\"{Page}?later={town}\">Skip</a>", first);
        Assert.Contains($"name=\"ids\" value=\"{water}\"", skipped);
        Assert.Contains($"name=\"later\" value=\"{town}\"", skipped);
        Assert.True(list.IndexOf($"?vraag={town}", StringComparison.Ordinal)
            < list.IndexOf($"?vraag={water}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_field_that_still_has_a_value_stays_in_sight_when_its_chip_is_not_ticked()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var asked = await Answer(browser, Ids(), ("Lines", $"{line}"), ("Reason", "cadeau"));
        var styles = await browser.GetStringAsync("/app.css");
        var script = await browser.GetStringAsync("/answer.js");

        Assert.Contains("name=\"Reason\" value=\"cadeau\" placeholder=\" \"", asked);
        Assert.Contains(".for-own:has(option[value=\"\"]:checked)", styles);
        Assert.Contains(".for-else:has(input:placeholder-shown)", styles);
        Assert.Contains("if (!ticked('transfer'))", script);
        Assert.Contains("if (!ticked('else'))", script);
    }

    [Fact]
    public async Task Changing_the_split_keeps_the_skipped_questions()
    {
        var browser = await SignedIn();
        var property = AddLine("Property", 300m);
        var sewer = AddLine("Sewer", 200m);
        await Import(browser, Row("T1", "02-12-2026", "500,00", Town), Row("W1", "01-12-2026", "20,00", Water));
        var town = Store.Unplaced().Single(row => row.Transaction.Reference == "T1").Id;
        var water = Store.Unplaced().Single(row => row.Transaction.Reference == "W1").Id;

        var saved = await Answer(browser, [water], ("Lines", $"{property}"), ("Lines", $"{sewer}"), ("later", $"{town}"));

        Assert.Contains($"?split={Key(saved)}&later={town}#split", saved);
    }

    private long AddLine(string name, decimal yearly, string part) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Wonen", name, part, LineKind.Bill, new AmountVersion(yearly, Rhythm.EveryMonths(12), null)),
        User);

    private long AddLine(string name, decimal yearly) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(yearly, Rhythm.EveryMonths(12), null)),
        User);

    private string Allocations() => (string)Scalar(
        "SELECT group_concat(part) FROM (SELECT t.reference || ' ' || a.line_id || ' ' || a.cents AS part " +
        "FROM allocation a JOIN bank_transaction t ON t.id = a.transaction_id ORDER BY t.reference, a.line_id)");

    private object Scalar(string sql, params (string Name, object Value)[] values)
    {
        using var connection = _host.Services.GetRequiredService<Database>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);

        return command.ExecuteScalar()!;
    }

    private List<long> Ids() => Store.Unplaced().Select(row => row.Id).ToList();

    private async Task Import(HttpClient browser, params string[] rows)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");

        await Read(await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows])));
    }

    private static string Row(string reference, string date, string amount, string counter, string creditor = "") =>
        $"{Bills};{date};EUR;Afschrijvingen;{amount};{counter};Voorbeeld Water;Incasso;Termijn;;{creditor};{reference}";

    private static async Task<string> Answer(HttpClient browser, List<long> ids, params (string, string)[] fields)
    {
        var html = await browser.GetStringAsync(ImportPage);
        var token = Token().Match(html);
        var form = fields.Select(field => KeyValuePair.Create(field.Item1, field.Item2))
            .Append(KeyValuePair.Create("ids", string.Join(',', ids)))
            .Append(KeyValuePair.Create("__RequestVerificationToken", token.Groups[1].Value));

        return await Followed(browser, await browser.PostAsync(Page, new FormUrlEncodedContent(form)));
    }

    private static async Task<string> Followed(HttpClient browser, HttpResponseMessage response) =>
        await Read(response.StatusCode == HttpStatusCode.Redirect
            ? await browser.GetAsync(response.Headers.Location)
            : response);

    private async Task<string> Post(HttpClient browser, string url, params (string, string)[] fields) =>
        await Followed(browser, await TemporaryHost.Submit(browser, ImportPage, url, fields));

    private static string Key(string page) => Regex.Match(page, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;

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

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
