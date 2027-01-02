using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class TransactionsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties";
    private const string RulesPage = "/transacties/regels";
    private const string Bills = "NL00TEST0123456789";
    private const string Shop = "NL00TEST0000000001";
    private const string User = "aad:test:sam";

    private readonly TemporaryHost _host = new();

    public TransactionsPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore Rules => _host.Services.GetRequiredService<RuleStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task A_line_shows_only_its_part_of_a_split_payment_and_the_total_counts_that_part()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var split = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var whole = Add("2026-04-01", -5m, "Waterbedrijf Voorbeeld");
        var earlier = Add("2025-04-01", -100m, "Vorig jaar");
        Store.Place(split, new Placement.OnLines([(water, -10m), (sewer, -20m)]), new PlacedBy.Person(User));
        Store.Place(whole, new Placement.OnLines([(water, -5m)]), new PlacedBy.Person(User));
        Store.Place(earlier, new Placement.OnLines([(water, -100m)]), new PlacedBy.Person(User));

        var page = await Get(browser, $"{Page}?regel={water}&van=2026-01-01&tot=2026-12-31");

        Assert.Contains("2 payments on Wonen · Water</span><strong>Paid € 15,00</strong>", page);
        Assert.Contains("Part of -€ 30,00", page);
        Assert.DoesNotContain("Wonen · Riool:", page);
        Assert.DoesNotContain("Vorig jaar", page);
        Assert.Contains($"href=\"/transacties?regel={water}\">3 payments</a>", await Get(browser, $"/budget/regel/{water}"));
    }

    [Fact]
    public async Task Money_that_came_back_on_a_line_shows_paid_came_back_own_costs_and_the_budget()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        Store.Place(Add("2026-03-01", -1000m, "Waterbedrijf"), new Placement.OnLines([(water, -1000m)]), new PlacedBy.Person(User));
        Store.Place(Add("2026-05-01", 400m, "Werkgever"), new Placement.OnLines([(water, 400m)]), new PlacedBy.Person(User));
        const string period = "van=2026-01-01&tot=2026-12-31";

        var list = Text(await Get(browser, $"{Page}?regel={water}&{period}"));
        var line = Text(await Get(browser, $"/budget/regel/{water}"));
        var march = Text(await Get(browser, $"{Page}?regel={water}&van=2026-03-01&tot=2026-03-31"));
        var searched = Text(await Get(browser, $"{Page}?regel={water}&{period}&zoek=W"));

        Assert.Contains("Paid € 1.000,00 Came back € 400,00 Own costs € 600,00 " +
            "Budget 1 January 2026 up to and including 31 December 2026 € 100,00", list);
        Assert.Contains("Paid € 1.000,00 Came back € 400,00 Own costs € 600,00 Budget 1 March 2026", line);
        Assert.Contains("Paid € 1.000,00", march);
        Assert.DoesNotContain("Came back", march);
        Assert.Contains("Own costs € 600,00", searched);
        Assert.DoesNotContain("Budget 1 January", searched);
    }

    [Fact]
    public async Task More_that_came_back_than_was_paid_is_said_in_words()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        Store.Place(Add("2026-03-01", -100m, "Waterbedrijf"), new Placement.OnLines([(water, -100m)]), new PlacedBy.Person(User));
        Store.Place(Add("2026-05-01", 150m, "Werkgever"), new Placement.OnLines([(water, 150m)]), new PlacedBy.Person(User));

        var list = Text(await Get(browser, $"{Page}?regel={water}"));

        Assert.Contains("Own costs € 50,00 more came back than was paid", list);
    }

    [Fact]
    public async Task A_settled_payment_says_so_and_can_be_placed_somewhere_else()
    {
        var browser = await SignedIn();
        var paid = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var back = Add("2026-03-02", 30m, "Kim Voorbeeld");
        var open = Store.Unplaced().ToDictionary(payment => payment.Id);
        _host.Services.GetRequiredService<SettlementStore>()
            .Settle([new Together(open[paid], [open[back]], PaidWith.PaidBack, null, 0m)], User);

        var list = await Get(browser, Page);
        var form = await Get(browser, $"{Page}/anders/{paid}");
        var saved = await Place(browser, $"{Page}/anders/{paid}", ("Lines", $"{AddLine("Water")}"));

        Assert.Contains("Settled, outside the budget", list);
        Assert.DoesNotContain("Outside the budget:", list);
        Assert.DoesNotContain("value=\"lines\" checked", form);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(back, Assert.Single(Store.Unplaced()).Id);
    }

    [Fact]
    public async Task A_corrected_payment_is_on_the_new_line_and_no_longer_on_the_old_one()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var other = Add("2026-02-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(rule));
        Store.Place(other, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(rule));
        var list = await Get(browser, $"{Page}?regel={water}");
        Assert.Contains($"By the rule: money you pay to account {Shop}", list);
        var link = Link().Match(list).Groups[1].Value;
        Assert.StartsWith($"/transacties/anders/{payment}?", link);

        var saved = await Place(browser, link, ("Lines", $"{sewer}"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("is now on: Wonen · Riool.", after);
        Assert.Contains("The rule that placed this payment before still exists", after);
        Assert.Contains("1 payment on Wonen · Water", after);
        var moved = await Get(browser, $"{Page}?regel={sewer}");
        Assert.Contains("1 payment on Wonen · Riool</span><strong>Paid € 30,00</strong>", moved);
        Assert.Contains("Placed by", moved);
    }

    [Fact]
    public async Task A_correction_that_is_always_so_replaces_the_rule()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var old = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(old));

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Lines", $"{sewer}"), ("Always", "true"));

        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("<p>Saved: Gemeente Voorbeeld, -€ 30,00, 1 March 2026</p>", after);
        Assert.Contains("<p>It is now on: Wonen · Riool.</p>", after);
        Assert.Contains("<p>This replaces an earlier rule for new payments.</p>", after);
        Assert.Equal(new RuleTarget.Lines([sewer]), Assert.Single(Rules.All()).Target);
    }

    [Fact]
    public async Task An_answer_goes_before_a_stronger_rule_that_also_places_another_payment_and_undo_keeps_it()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var stronger = Rules.Add(new Rule(0, Shop, null, null, "Termijn", false, new RuleTarget.Lines([water])), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(stronger));
        var other = Add("2026-02-01", -30m, "Voorbeeld Riool");
        Store.Place(other, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(stronger));

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Lines", $"{sewer}"), ("Always", "true"));

        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains(
            "<p>New payments like this go there too. The rule that placed this payment before still exists.</p>", after);
        Assert.DoesNotContain("This replaces an earlier rule", after);
        var made = Assert.Single(Rules.All(), rule => rule.Exact);
        Assert.Equal("Gemeente Voorbeeld", made.TextContains);
        var next = Add("2026-04-01", -30m, "Gemeente Voorbeeld");
        var elsewhere = Add("2026-04-02", -30m, "Voorbeeld Riool");
        var own = Store.Accounts();
        var all = Store.Payments().ToDictionary(one => one.Id);
        Assert.Equal(new RuleTarget.Lines([sewer]), Core.Rules.Match(all[next].Transaction, own, Rules.All()));
        Assert.Equal(new RuleTarget.Lines([water]), Core.Rules.Match(all[elsewhere].Transaction, own, Rules.All()));
    }

    [Fact]
    public async Task A_new_rule_says_how_many_other_payments_it_places_at_once()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Add("2026-02-01", -30m, "Gemeente Voorbeeld");
        Add("2026-01-01", -30m, "Gemeente Voorbeeld");

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Lines", $"{water}"), ("Always", "true"));

        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("<p>New payments like this go there too. Also placed now: 2 payments.</p>", after);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_notice_about_an_old_rule_that_still_exists_has_three_lines_and_one_link()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var old = Rules.Add(new Rule(0, null, null, null, "Voorbeeld", null, new RuleTarget.Lines([water])), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(old));
        Add("2026-02-01", -30m, "Gemeente Voorbeeld");

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Lines", $"{sewer}"), ("Always", "true"));

        var after = await Get(browser, saved.Headers.Location!.ToString());
        var notice = Regex.Match(after, "<section class=\"saved\" role=\"status\">(.*?)</section>", RegexOptions.Singleline)
            .Groups[1].Value;
        Assert.Contains(
            "<p>Also placed now: 1 payment. The rule that placed this payment before still exists.</p>", notice);
        Assert.Contains("New payments like this go there too.</p>", notice);
        Assert.Equal(3, Regex.Count(notice, "<p>"));
        Assert.Equal(1, Regex.Count(notice, "<a "));
        Assert.Contains($"href=\"/transacties/regels#regel-{old}\">See the rules</a>", notice);
    }

    [Fact]
    public async Task A_split_made_by_hand_is_shown_again_and_stays_when_it_is_not_changed()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -7m), (sewer, -23m)]), new PlacedBy.Person(User));
        var url = $"/transacties/anders/{payment}";
        (string, string)[] chosen = [("Lines", $"{water}"), ("Lines", $"{sewer}")];

        var split = await Get(browser, $"{url}?split=true");

        Assert.Contains($"name=\"Parts[{water}]\" value=\"7,00\"", split);
        Assert.Contains($"name=\"Parts[{sewer}]\" value=\"23,00\"", split);

        await Place(browser, url, [.. chosen, ($"Parts[{water}]", "7,00"), ($"Parts[{sewer}]", "23,00")]);

        Assert.Equal([-7m, -23m], Store.Payments().Single().Parts.Select(part => part.Amount));
    }

    [Fact]
    public async Task A_correction_on_several_lines_is_saved_at_once_and_its_split_can_be_changed()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Person(User));
        var url = $"/transacties/anders/{payment}";

        var asked = await Read(await Place(browser, url, ("Other", "else"), ("Reason", "cadeau"),
            ("Lines", $"{water}")));

        Assert.Contains("You filled in budget lines and a reason.", asked);

        var saved = await Place(browser, url, ("Lines", $"{water}"), ("Lines", $"{sewer}"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("is now on 2 lines.", after);
        Assert.Contains($"href=\"{url}?split=true&terug=%2Ftransacties\">Change the split</a>", after);
        Assert.Equal([-15m, -15m], Store.Payments().Single().Parts.Select(part => part.Amount));
    }

    [Fact]
    public async Task A_correction_to_a_kind_with_a_missing_value_is_asked_about_and_not_saved()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));

        var asked = await Read(await Place(browser, $"/transacties/anders/{payment}",
            ("Other", "else"), ("Lines", $"{water}")));

        Assert.Contains("Enter a reason why this is outside the budget.", asked);
        Assert.Equal(water, Store.Payments().Single().Parts.Single().LineId);
    }

    [Fact]
    public async Task Placing_differently_does_not_make_a_rule_unless_it_is_ticked()
    {
        var browser = await SignedIn();
        AddLine("Water");
        Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var row = new BankTransaction(Bills, "C1", new DateOnly(2026, 3, 2), -20m, Shop, "Gemeente Voorbeeld",
            "Incasso", "Termijn", null, "NL00ZZZ000000000000");
        var payment = Store.Import([row], "knab.csv", User).Added.Single().Id;

        var form = await Get(browser, $"/transacties/anders/{payment}");

        Assert.Contains("name=\"Always\" value=\"true\"", form);
        Assert.DoesNotContain("name=\"Always\" value=\"true\" checked", form);
    }

    [Fact]
    public async Task The_correction_form_keeps_the_address_to_go_back_to()
    {
        var browser = await SignedIn();
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var url = $"/transacties/anders/{payment}?terug=%2Ftransacties%3Fdoor%3D3";
        var html = await browser.GetStringAsync(url);
        var action = Regex.Match(html, "<form [^>]*class=\"answer\"[^>]*>").Value;
        var target = Regex.Match(action, "action=\"([^\"]*)\"");

        var saved = await Post(browser, target.Success ? WebUtility.HtmlDecode(target.Groups[1].Value) : url, html,
            ("terug", Hidden(html, "terug")), ("Other", "else"), ("Reason", "cadeau"));

        Assert.NotEmpty(action);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.StartsWith("/transacties?door=3&melding=", saved.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_payment_that_was_placed_differently_meanwhile_is_not_overwritten()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Person(User));
        var url = $"/transacties/anders/{payment}";
        var form = await browser.GetStringAsync(url);
        Store.Place(payment, new Placement.Outside("feest"), new PlacedBy.Person(User));

        var page = await Read(await Post(browser, url, form, ("Lines", $"{water}")));

        Assert.Contains("This payment was placed differently in the meantime, so nothing is saved.", page);
        Assert.Contains("Outside the budget: feest", page);
        Assert.Equal("feest", Store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public async Task The_list_of_a_rule_shows_and_counts_only_what_the_rule_placed()
    {
        var browser = await SignedIn();
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Outside("cadeau")), User);
        var byRule = Add("2026-03-01", -30m, "Door regel");
        var byHand = Add("2026-02-01", -20m, "Met de hand");
        Store.Place(byRule, new Placement.Outside("cadeau"), new PlacedBy.Rule(rule));
        Store.Place(byHand, new Placement.Outside("cadeau"), new PlacedBy.Person(User));

        var page = await Get(browser, $"{Page}?door={rule}");

        Assert.Contains("1 payment</span><strong>Total -€ 30,00</strong>", page);
        Assert.Contains("Door regel", page);
        Assert.DoesNotContain("Met de hand", page);
    }

    [Fact]
    public async Task A_payment_to_an_own_account_cannot_be_made_into_a_rule()
    {
        const string savings = "NL00TEST0000000002";
        var browser = await SignedIn();
        var bills = Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");
        Store.AddAccount(savings, "Sparen", AccountKind.Pot, "joint");
        var row = new BankTransaction(Bills, "S1", new DateOnly(2026, 3, 1), -30m, savings, "Sparen", "Overschrijving",
            "Inleg", null, null);
        var payment = Store.Import([row], "knab.csv", User).Added.Single().Id;
        Assert.Equal(bills, Store.Payments().Single().AccountId);
        var url = $"/transacties/anders/{payment}";

        var form = await Get(browser, url);

        Assert.Contains("Pennywise recognises the own account and sees such payments as a transfer.", form);
        Assert.DoesNotContain("name=\"Always\"", form);
        Assert.DoesNotContain("Always do this from now on", form);

        var saved = await Place(browser, url, ("Other", "else"), ("Reason", "cadeau"), ("Always", "true"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Empty(Rules.All());
        Assert.Equal("cadeau", Store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public async Task After_saving_an_address_outside_the_list_is_not_followed()
    {
        var browser = await SignedIn();
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");

        var saved = await Place(browser, $"/transacties/anders/{payment}?terug=https%3A%2F%2Fexample.com",
            ("Other", "else"), ("Reason", "cadeau"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.StartsWith("/transacties?melding=", saved.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Removing_a_rule_with_back_to_the_questions_puts_exactly_its_payments_there()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var byRule = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var byHand = Add("2026-02-01", -20m, "Gemeente Voorbeeld");
        Store.Place(byRule, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(rule));
        Store.Place(byHand, new Placement.OnLines([(water, -20m)]), new PlacedBy.Person(User));
        var hand = Store.Payments().Single(payment => payment.Id == byHand).Parts;

        var confirm = await Get(browser, $"{RulesPage}?weg={rule}");
        Assert.Contains($"Money you pay to account {Shop}, goes to Wonen · Water.", confirm);
        Assert.Contains($"href=\"/transacties?door={rule}\">Used for 1 payment</a>", confirm);
        Assert.Contains("Do the payments of this rule go back to the questions?", confirm);

        var after = await Remove(browser, rule, "true");

        Assert.Contains("Back to the questions: 1 payment.", after);
        Assert.Contains("There are no rules yet.", after);
        Assert.Equal([byRule], Store.Unplaced().Select(row => row.Id));
        Assert.Equal(hand, Store.Payments().Single(payment => payment.Id == byHand).Parts);
    }

    [Fact]
    public async Task Removing_a_rule_can_leave_its_payments_where_they_are()
    {
        var browser = await SignedIn();
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Outside("cadeau")), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Rule(rule));

        var after = await Remove(browser, rule, "false");

        Assert.Contains("Left where they were: 1 payment.", after);
        Assert.Empty(Rules.All());
        Assert.Empty(Store.Unplaced());
        Assert.Contains("By a rule that no longer exists", await Get(browser, Page));
        var gone = await Get(browser, $"{RulesPage}?weg={rule}");
        Assert.Contains("<section class=\"notice\" role=\"status\">", gone);
        Assert.Contains("This rule is already removed.", gone);
    }

    [Fact]
    public async Task Removing_a_rule_says_when_another_rule_will_place_its_payments_again()
    {
        var browser = await SignedIn();
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Outside("cadeau")), User);
        Rules.Add(new Rule(0, null, null, null, "Voorbeeld", false, new RuleTarget.Outside("feest")), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Rule(rule));

        var after = await Remove(browser, rule, "true");

        Assert.Contains("another rule also matches 1 payment of these.", after);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_payment_placed_by_hand_names_who_placed_it()
    {
        var browser = await SignedIn();
        var users = _host.Services.GetRequiredService<Users>();
        var signedIn = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        users.Rename(signedIn, "Noor Voorbeeld");
        var water = AddLine("Water");
        Store.Place(Add("2026-03-01", -30m, "Winkel"), new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(signedIn));
        Store.Place(Add("2026-02-01", -10m, "Winkel"), new Placement.OnLines([(water, -10m)]), new PlacedBy.Person(User));

        var page = await Get(browser, Page);

        Assert.Contains("Placed by Noor Voorbeeld", page);
        Assert.Contains("Placed by somebody who is no longer on the list", page);
    }

    [Theory]
    [InlineData("%25", "10% korting")]
    [InlineData("_", "order_1")]
    public async Task A_search_for_a_percent_or_underscore_finds_that_sign(string search, string found)
    {
        var browser = await SignedIn();
        Add("2026-03-01", -1m, "10% korting");
        Add("2026-03-02", -2m, "order_1");
        Add("2026-03-03", -4m, "gewoon");

        var page = await Get(browser, $"{Page}?zoek={search}");

        Assert.Contains(found, page);
        Assert.Contains("1 payment</span>", page);
        Assert.DoesNotContain("gewoon", page);
        Assert.Contains("Of these not placed yet: 1 payment", page);
    }

    [Fact]
    public async Task A_page_has_a_hundred_rows_and_the_total_is_of_the_whole_list()
    {
        var browser = await SignedIn();
        foreach (var number in Enumerable.Range(1, 101))
            Add("2026-03-01", -1m, $"Winkel {number}");

        var first = await Get(browser, $"{Page}?zoek=Winkel");
        var second = await Get(browser, $"{Page}?zoek=Winkel&pagina=2");

        Assert.Contains("101 payments</span><strong>Total -€ 101,00</strong>", first);
        Assert.Equal(100, Row().Count(first));
        Assert.Contains("href=\"/transacties?zoek=Winkel&pagina=2\">Show earlier</a>", first);
        Assert.Equal(1, Row().Count(second));
        Assert.Contains("Total -€ 101,00", second);
    }

    [Fact]
    public async Task A_filter_that_cannot_be_read_is_named()
    {
        var browser = await SignedIn();
        Add("2026-03-01", -1m, "Winkel");

        var page = await Get(browser, $"{Page}?regel=99&van=morgen");

        Assert.Contains("This budget line does not exist.", page);
        Assert.Contains("That date is not right: “morgen”.", page);
        Assert.Equal(1, Row().Count(page));
    }

    [Fact]
    public async Task The_list_of_an_account_shows_only_its_payments_and_keeps_that_choice()
    {
        var browser = await SignedIn();
        Add("2026-03-01", -30m, "Van de lasten");
        const string other = "NL00TEST0000000009";
        Store.AddAccount(other, "Gezamenlijk", AccountKind.Joint, "joint");
        Store.Import(
            [new BankTransaction(other, "other-1", new DateOnly(2026, 3, 2), -20m, Shop, "Van de ander", "Incasso", "Termijn", null, null)],
            "knab.csv", User);
        var account = Store.Accounts().Single(known => known.Name == "Lasten").Id;

        var page = await Get(browser, $"{Page}?rekening={account}");

        Assert.Contains("1 payment</span><strong>Total -€ 30,00</strong>", page);
        Assert.Contains("You only see payments of the account <bdi>Lasten</bdi>.", page);
        Assert.Contains($"<input type=\"hidden\" name=\"rekening\" value=\"{account}\">", page);
        Assert.DoesNotContain("Van de ander", page);
    }

    [Fact]
    public async Task An_account_that_does_not_exist_is_named()
    {
        var browser = await SignedIn();
        Add("2026-03-01", -1m, "Winkel");

        var page = await Get(browser, $"{Page}?rekening=99");

        Assert.Contains("This account does not exist. You see the payments of all accounts.", page);
        Assert.Equal(1, Row().Count(page));
    }

    [Fact]
    public async Task A_period_that_ends_before_it_starts_is_named()
    {
        var browser = await SignedIn();
        Add("2026-03-01", -1m, "Winkel");

        var page = await Get(browser, $"{Page}?van=2026-04-01&tot=2026-02-01");

        Assert.Contains("“From” is after “Up to and including”, so nothing falls in this period.", page);
        Assert.Contains("0 payments</span>", page);
    }

    [Fact]
    public async Task A_payment_that_does_not_exist_cannot_be_placed_differently()
    {
        var browser = await SignedIn();

        var response = await browser.GetAsync("/transacties/anders/99");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("This payment does not exist.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Without_payments_the_page_points_to_the_import()
    {
        var browser = await SignedIn();

        Assert.Contains("There are no payments yet.", await Get(browser, Page));
    }

    [Fact]
    public async Task A_line_of_a_person_has_the_person_before_it_and_never_behind_it()
    {
        var browser = await SignedIn();
        var motor = Budget.AddLine(new NewLine("Sam", "Motorcycle", "Insurance", null, LineKind.Bill,
            new AmountVersion(58.40m, Rhythm.EveryMonths(1), null)), User);
        Store.Place(Add("2026-03-16", -58.40m, "Motor Voorbeeld"), new Placement.OnLines([(motor, -58.40m)]), new PlacedBy.Person(User));

        var page = await Get(browser, Page);
        var filtered = await Get(browser, $"{Page}?regel={motor}");

        Assert.Contains("<b class=\"person\">Sam</b><span>Insurance</span><small>Motorcycle</small>", page);
        Assert.Contains("on Sam: Motorcycle · Insurance</span>", filtered);
        Assert.DoesNotContain("· Sam", page);
        Assert.DoesNotContain("· Sam", filtered);
    }

    [Theory]
    [InlineData("58,40")]
    [InlineData("Motor+Voorbeeld")]
    [InlineData("Motorcycle")]
    public async Task A_search_finds_an_amount_a_name_and_a_budget_line(string search)
    {
        var browser = await SignedIn();
        var motor = Budget.AddLine(new NewLine("Sam", "Motorcycle", "Insurance", null, LineKind.Bill,
            new AmountVersion(58.40m, Rhythm.EveryMonths(1), null)), User);
        Store.Place(Add("2026-03-16", -58.40m, "Motor Voorbeeld"), new Placement.OnLines([(motor, -58.40m)]), new PlacedBy.Person(User));
        Add("2026-03-17", -12m, "Winkel");

        var page = await Get(browser, $"{Page}?zoek={search}");

        Assert.Equal(1, Row().Count(page));
        Assert.Contains("<strong>Motor Voorbeeld</strong>", page);
    }

    [Fact]
    public async Task The_chip_to_do_has_the_number_of_the_menu_and_shows_what_is_not_placed()
    {
        var browser = await SignedIn();
        Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Add("2026-03-02", -20m, "Winkel");
        Store.Place(Add("2026-03-03", -10m, "Kapper"), new Placement.Outside("cadeau"), new PlacedBy.Person(User));

        var page = await Get(browser, $"{Page}?toon=te-doen");

        Assert.Contains("Transactions (2)</a>", page);
        Assert.Contains("To do <b>2</b></a>", page);
        Assert.Equal(2, Row().Count(page));
        Assert.Contains(">What was this for?</a>", page);
        Assert.DoesNotContain("Kapper", page);
    }

    [Fact]
    public async Task A_split_payment_says_in_how_many_parts_and_shows_them_when_opened()
    {
        var browser = await SignedIn();
        var parts = new[] { "Building", "Contents", "Legal", "Liability", "Travel" }
            .Select(part => Budget.AddLine(new NewLine("joint", "Home", "Insurance", part, LineKind.Bill,
                new AmountVersion(10m, Rhythm.EveryMonths(1), null)), User))
            .ToList();
        Store.Place(Add("2026-03-18", -50m, "Verzekeraar"),
            new Placement.OnLines([.. parts.Select(line => (line, -10m))]), new PlacedBy.Person(User));

        var page = await Get(browser, Page);

        Assert.Contains("<span>Insurance, 5 parts</span><small>Home</small>", page);
        Assert.Equal(5, Regex.Count(page, "<li><span>"));
        Assert.Contains("Insurance (Travel) <small>Home</small>\n</span><span class=\"n\">− € 10<small>,00</small>", page);
    }

    [Fact]
    public async Task Months_say_what_went_out_and_came_in_without_moves_between_own_accounts()
    {
        const string savings = "NL00TEST0000000002";
        var browser = await SignedIn();
        Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Add("2026-03-02", 100m, "Werkgever");
        var other = Store.AddAccount(savings, "Sparen", AccountKind.Pot, "joint");
        Store.Place(Add("2026-03-03", -400m, "Sparen"), new Placement.Transfer(other), new PlacedBy.Person(User));

        var all = await Get(browser, Page);
        var own = await Get(browser, $"{Page}?toon=eigen");

        Assert.Contains("<h2>March 2026<span class=\"n\">− € 30<small>,00</small></span><span class=\"n in\">+ € 100<small>,00</small>", all);
        Assert.Contains("The totals of a month leave out moves between own accounts.", all);
        Assert.Contains("class=\"tx move\"", all);
        Assert.Contains("<span>Sparen</span>", all);
        Assert.Contains("<h2>March 2026<span class=\"n\">− € 400<small>,00</small>", own);
    }

    [Fact]
    public async Task A_changed_payment_comes_back_open_at_the_same_row_on_the_list_and_on_the_line()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));
        var line = await Get(browser, $"/budget/regel/{sewer}");
        Assert.DoesNotContain("id=\"payments\"", line);
        var link = Link().Match(await Get(browser, Page)).Groups[1].Value;

        var saved = await Place(browser, link, ("Lines", $"{sewer}"));
        var after = await Get(browser, saved.Headers.Location!.OriginalString);

        Assert.EndsWith($"&rij={payment}", saved.Headers.Location!.OriginalString);
        Assert.Contains($"id=\"r{payment}\" open", after);
        Assert.Contains("<summary autofocus", after);

        var onLine = await Get(browser, $"/budget/regel/{sewer}");
        var fromLine = Link().Match(onLine).Groups[1].Value;
        var back = await Place(browser, fromLine, ("Other", "else"), ("Reason", "cadeau"));

        Assert.Contains($"id=\"r{payment}\"", onLine);
        Assert.StartsWith($"/budget/regel/{sewer}?melding=", back.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(back.Headers.Location!.OriginalString)).StatusCode);
    }

    [Fact]
    public async Task Split_is_offered_for_money_paid_and_leads_back_to_where_it_was_opened()
    {
        const string savings = "NL00TEST0000000002";
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");
        Store.AddAccount(savings, "Sparen", AccountKind.Pot, "joint");
        var split = Add("2026-03-04", -30m, "Gemeente Voorbeeld");
        var paid = Add("2026-03-03", -20m, "Waterbedrijf Voorbeeld");
        var received = Add("2026-03-02", 100m, "Werkgever");
        var move = Store.Import(
            [new BankTransaction(Bills, "S1", new DateOnly(2026, 3, 1), -40m, savings, "Sparen", "Overschrijving",
                "Inleg", null, null)], "knab.csv", User).Added.Single().Id;
        Store.Place(split, new Placement.OnLines([(water, -10m), (sewer, -20m)]), new PlacedBy.Person(User));
        Store.Place(paid, new Placement.OnLines([(water, -20m)]), new PlacedBy.Person(User));
        Store.Place(received, new Placement.OnLines([(water, 100m)]), new PlacedBy.Person(User));

        var list = await Get(browser, Page);
        var line = await Get(browser, $"/budget/regel/{water}");

        foreach (var (page, back) in new[] { (list, "%2Ftransacties"), (line, $"%2Fbudget%2Fregel%2F{water}") })
        {
            Assert.Contains($"href=\"/transacties/anders/{split}?split=true&terug={back}\">Split</a>", page);
            Assert.Contains($"href=\"/transacties/rekening/{paid}?terug={back}\">Split</a>", page);
            Assert.DoesNotContain($"/transacties/rekening/{split}?", page);
            Assert.DoesNotContain($"/transacties/rekening/{received}?", page);
            Assert.DoesNotContain($"/transacties/anders/{received}?split=true", page);
        }

        Assert.Contains($"id=\"r{move}\"", list);
        Assert.DoesNotContain($"/transacties/rekening/{move}?", list);
        Assert.DoesNotContain($"/transacties/anders/{move}?split=true", list);
        Assert.Equal(2, Regex.Count(list, ">Split</a>"));
    }

    [Fact]
    public async Task A_saved_payment_that_stays_on_its_line_says_so_once_at_its_row()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var payment = AddOnLine(water, "2026-03-01");
        var link = Link().Match(await Get(browser, $"/budget/regel/{water}")).Groups[1].Value;

        var saved = await Place(browser, link, ("Lines", $"{water}"), ("Lines", $"{sewer}"));
        var after = await Get(browser, saved.Headers.Location!.OriginalString);

        Assert.Equal(1, Regex.Count(after, "is now on 2 lines\\."));
        Assert.Matches($"<div id=\"saved\">[\\s\\S]*is now on 2 lines\\.[\\s\\S]*id=\"r{payment}\" open", after);
        Assert.True(after.IndexOf("id=\"payments\"", StringComparison.Ordinal) < after.IndexOf("id=\"saved\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_payment_on_the_page_of_its_line_does_not_repeat_the_line_and_opens_where_asked()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var other = Add("2026-02-01", -30m, "Waterbedrijf Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));
        Store.Place(other, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));

        var line = await Get(browser, $"/budget/regel/{water}?rij={other}");
        var filtered = await Get(browser, $"{Page}?regel={water}");

        foreach (var page in new[] { line, filtered })
        {
            Assert.Equal(2, Regex.Count(page, "<span></span><small></small>"));
            Assert.DoesNotContain("<span>Water</span>", page[page.IndexOf("<section class=\"txm\">", StringComparison.Ordinal)..]);
        }

        Assert.Contains($"id=\"r{other}\" open", line);
        Assert.DoesNotContain($"id=\"r{payment}\" open", line);
    }

    [Fact]
    public async Task The_page_of_a_line_has_the_twenty_newest_payments_and_the_one_that_is_asked_for()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var oldest = AddOnLine(water, "2025-01-01");
        foreach (var number in Enumerable.Range(1, 20))
            AddOnLine(water, "2026-03-01");

        var line = await Get(browser, $"/budget/regel/{water}");
        var asked = await Get(browser, $"/budget/regel/{water}?rij={oldest}");

        Assert.Equal(20, Row().Count(line));
        Assert.DoesNotContain($"id=\"r{oldest}\"", line);
        Assert.Contains($"href=\"/transacties?regel={water}\">All 21 payments of this line</a>", line);
        Assert.Equal(21, Row().Count(asked));
        Assert.Contains($"id=\"r{oldest}\" open", asked);
    }

    [Fact]
    public async Task A_line_that_is_not_saved_still_shows_its_payments()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        AddOnLine(water, "2026-03-01");
        var url = $"/budget/regel/{water}";
        var seen = Hidden(await Get(browser, url), "Seen");

        var page = await Read(await TemporaryHost.Submit(browser, url, url, ("Seen", seen), ("Amount", "")));

        Assert.Contains("Nothing is saved. Look at the fields with a message.", page);
        Assert.Equal(1, Row().Count(page));
    }

    [Fact]
    public async Task A_row_past_the_first_page_is_shown_open_on_its_own_page()
    {
        var browser = await SignedIn();
        var oldest = Add("2025-01-01", -1m, "Bakker Voorbeeld");
        foreach (var number in Enumerable.Range(1, 100))
            Add("2026-03-01", -1m, $"Winkel {number}");

        var page = await Get(browser, $"{Page}?rij={oldest}");

        Assert.Contains("Page 2 of 2", page);
        Assert.Contains($"id=\"r{oldest}\" open", page);
    }

    [Fact]
    public async Task A_person_chip_shows_only_the_part_of_that_person()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var gym = Budget.AddLine(new NewLine("Sam", "Sport", "Gym", null, LineKind.Bill,
            new AmountVersion(10m, Rhythm.EveryMonths(1), null)), User);
        Store.Place(Add("2026-03-01", -30m, "Sportschool"), new Placement.OnLines([(water, -20m), (gym, -10m)]), new PlacedBy.Person(User));
        Add("2026-03-02", -5m, "Winkel");

        var page = await Get(browser, $"{Page}?wie=Sam");
        var unknown = await Get(browser, $"{Page}?wie=Nobody");

        Assert.Equal(1, Row().Count(page));
        Assert.Contains("Part of -€ 30,00", page);
        Assert.Contains("1 payment</span><strong>Total -€ 10,00</strong>", page);
        Assert.Contains("This choice does not exist.", unknown);
    }

    [Fact]
    public async Task An_opened_split_payment_on_a_filtered_list_still_shows_every_part()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        Store.Place(Add("2026-03-01", -30m, "Gemeente Voorbeeld"),
            new Placement.OnLines([(water, -10m), (sewer, -20m)]), new PlacedBy.Person(User));

        var line = await Get(browser, $"/budget/regel/{water}");
        var filtered = await Get(browser, $"{Page}?regel={water}");

        foreach (var page in new[] { line, filtered })
        {
            Assert.Contains("<dt>Parts</dt>", page);
            Assert.Equal(2, Regex.Count(page, "<li><span>"));
            Assert.Contains("Water <small>Wonen</small>", page);
            Assert.Contains("Riool <small>Wonen</small>", page);
            Assert.Contains("<span class=\"n amount\">− € 10<small>,00</small>", page);
        }
    }

    [Fact]
    public async Task A_person_chip_shows_and_counts_the_deposit_of_that_person_only()
    {
        var browser = await SignedIn();
        const string joint = "NL00TEST0000000009";
        Store.AddAccount(joint, "Gezamenlijk", AccountKind.Joint, "joint");
        foreach (var person in new[] { "Sam", "Kim" })
        {
            Budget.AddLine(new NewLine(person, "Sport", "Gym", null, LineKind.Bill,
                new AmountVersion(10m, Rhythm.EveryMonths(1), null)), User);
        }

        var payment = Store.Import(
            [new BankTransaction(joint, "D1", new DateOnly(2026, 3, 2), 1500m, Shop, "Sam Voorbeeld", "Overschrijving", "Inleg", null, null)],
            "knab.csv", User).Added.Single().Id;
        Store.Place(payment, new Placement.Deposit("Sam", new DateOnly(2026, 3, 1)), new PlacedBy.Person(User));

        var all = await Get(browser, Page);
        var sam = await Get(browser, $"{Page}?wie=Sam");
        var kim = await Get(browser, $"{Page}?wie=Kim");

        Assert.Contains("<b class=\"person\">Sam</b><span>Monthly deposit</span>", all);
        Assert.Equal(1, Row().Count(sam));
        Assert.Contains("<small>deposit for March</small>", sam);
        Assert.Contains("<span>Monthly deposit</span>", sam);
        Assert.DoesNotContain("<b class=\"person\">Sam</b>", sam);
        Assert.Contains("1 payment</span><strong>Total € 1.500,00</strong>", sam);
        Assert.Equal(0, Row().Count(kim));
        Assert.Contains("0 payments</span><strong>Total € 0,00</strong>", kim);
    }

    [Fact]
    public async Task A_filtered_list_does_not_repeat_its_filter_on_every_row()
    {
        const string savings = "NL00TEST0000000002";
        var browser = await SignedIn();
        Store.Place(Add("2026-03-01", -10m, "Kapper"), new Placement.Outside("cadeau"), new PlacedBy.Person(User));
        var other = Store.AddAccount(savings, "Sparen", AccountKind.Pot, "joint");
        Store.Place(Add("2026-03-03", -400m, "Sparen"), new Placement.Transfer(other), new PlacedBy.Person(User));

        var moves = await Get(browser, $"{Page}?toon=eigen");
        var outside = await Get(browser, $"{Page}?toon=buiten");

        Assert.Equal(1, Row().Count(moves));
        Assert.DoesNotContain("moved between own accounts", moves);
        Assert.Equal(1, Row().Count(outside));
        Assert.Contains("<span></span><small>cadeau</small>", outside);
    }

    [Fact]
    public async Task A_row_that_is_asked_for_is_shown_even_when_it_moved_to_another_page()
    {
        var browser = await SignedIn();
        var oldest = Add("2025-01-01", -1m, "Bakker Voorbeeld");
        foreach (var number in Enumerable.Range(1, 100))
            Add("2026-03-01", -1m, $"Winkel {number}");

        var page = await Get(browser, $"{Page}?pagina=1&rij={oldest}");

        Assert.Contains("Page 2 of 2", page);
        Assert.Contains($"id=\"r{oldest}\" open", page);
    }

    [Fact]
    public async Task A_rule_row_says_in_short_where_the_payments_go()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var glasses = Budget.AddLine(new NewLine("Kim", "Zorg", "Bril", null, LineKind.Bill,
            new AmountVersion(30m, Rhythm.Monthly, null)), User);
        Add("2026-01-01", -1m, "Made Up Shop");
        var pot = Store.AddAccount("NL00TEST0000000002", "Holiday pot", AccountKind.Pot, "joint");
        (RuleTarget Target, string Row)[] cases =
        [
            (new RuleTarget.Lines([water]), "Water Wonen"),
            (new RuleTarget.Lines([glasses]), "Kim Bril Zorg"),
            (new RuleTarget.Lines([water, sewer]), "Divided over 2 lines"),
            (new RuleTarget.Transfer(pot), "Transfer Holiday pot"),
            (new RuleTarget.Outside("A present"), "Not in the budget A present"),
            (new RuleTarget.Deposit("Kim"), "Kim Monthly deposit"),
            (new RuleTarget.Bill("made up"), "By what is in the bill"),
        ];
        var ids = cases.Select((one, index) =>
            Rules.Add(new Rule(0, null, null, null, $"Made Up {(char)('a' + index)}", null, one.Target,
                one.Target is RuleTarget.Deposit ? new AmountRange(1m, 2m) : null), User)).ToList();

        var page = await Get(browser, RulesPage);

        foreach (var (id, one) in ids.Zip(cases))
        {
            var row = Regex.Match(page, $"id=\"regel-{id}\".*?<span class=\"to\">(.*?)<span class=\"n\">",
                RegexOptions.Singleline).Groups[1].Value;
            Assert.Equal(one.Row, Text(row.Replace("><", "> <")).Trim());
        }
    }

    [Fact]
    public async Task A_rule_row_names_a_company_without_codes_and_otherwise_the_account()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var codes = Rules.Add(new Rule(0, null, null, "MNDT-1", "Termijn MNDT-1", null,
            new RuleTarget.Lines([water])), User);
        var account = Rules.Add(new Rule(0, Shop, null, null, null, null, new RuleTarget.Lines([water])), User);

        var page = await Get(browser, RulesPage);

        Assert.Contains("<span class=\"nm\">‘Termijn’</span>", Regex.Match(page, $"id=\"regel-{codes}\".*?</summary>",
            RegexOptions.Singleline).Value);
        Assert.Contains($"<span class=\"nm\">{Shop}</span>", Regex.Match(page, $"id=\"regel-{account}\".*?</summary>",
            RegexOptions.Singleline).Value);
    }

    private long AddLine(string name) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.EveryMonths(12), null)),
        User);

    private long Add(string date, decimal amount, string party)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");

        var row = new BankTransaction(Bills, Guid.NewGuid().ToString("N"), DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture),
            amount, Shop, party, "Incasso", "Termijn", null, null);
        return Store.Import([row], "knab.csv", User).Added.Single().Id;
    }

    private long AddOnLine(long line, string date)
    {
        var payment = Add(date, -1m, "Waterbedrijf Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(line, -1m)]), new PlacedBy.Person(User));
        return payment;
    }

    private static string Text(string html) =>
        Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ");

    private static async Task<string> Get(HttpClient browser, string url) => await Read(await browser.GetAsync(url));

    private static async Task<HttpResponseMessage> Place(HttpClient browser, string url, params (string, string)[] fields) =>
        await Post(browser, url, await browser.GetStringAsync(url), fields);

    private static async Task<HttpResponseMessage> Post(
        HttpClient browser, string url, string html, params (string, string)[] fields)
    {
        var form = fields.Select(field => KeyValuePair.Create(field.Item1, field.Item2))
            .Append(KeyValuePair.Create("seen", Hidden(html, "seen")))
            .Append(KeyValuePair.Create("__RequestVerificationToken", Hidden(html, "__RequestVerificationToken")));

        return await browser.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static async Task<string> Remove(HttpClient browser, long rule, string back)
    {
        var response = await TemporaryHost.Submit(
            browser, $"{RulesPage}?weg={rule}", RulesPage, ("id", $"{rule}"), ("back", back));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Get(browser, response.Headers.Location!.ToString());
    }

    private static string Hidden(string html, string name) => WebUtility.HtmlDecode(
        Regex.Match(html, $"name=\"{name}\"(?: type=\"hidden\")? value=\"([^\"]*)\"").Groups[1].Value);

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

    [GeneratedRegex("href=\"(/transacties/anders/[^\"]+)\"")]
    private static partial Regex Link();

    [GeneratedRegex("<details class=\"tx ")]
    private static partial Regex Row();
}
