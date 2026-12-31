using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class ChooseLinePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Questions = "/transacties/vragen";
    private const string Bills = "NL00TEST0123456789";
    private const string Shop = "NL00TEST0000000001";
    private const string SamAccount = "NL00TEST0000000007";
    private const string User = "aad:test:sam";

    private readonly TemporaryHost _host = new();

    public ChooseLinePageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore Rules => _host.Services.GetRequiredService<RuleStore>();

    [Fact]
    public async Task Each_line_is_a_button_under_the_tab_of_its_owner_and_the_person_comes_before_the_group()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var insurance = AddLine("Sam", "Motorcycle", "Insurance");
        var payment = Add(-30m);

        var asked = await Get(browser, Questions);

        Assert.Contains("<a href=\"#tab-0\" class=\"on\">Joint <small>1</small></a>", asked);
        Assert.Contains("<a href=\"#tab-1\">Sam <small>1</small></a>", asked);
        Assert.Contains("<a href=\"#tab-out\">Not in the budget</a>", asked);
        Assert.Matches($"<button class=\"pick1\" name=\"Pick\" value=\"{water}\"[^>]*><span>Water</span>", asked);
        Assert.Matches(
            $"<button class=\"pick1\" name=\"Pick\" value=\"{insurance}\"[^>]*><b class=\"person found-only\">Sam</b><span>Insurance</span><small class=\"found-only\">Motorcycle</small>",
            asked);
        Assert.Contains("<button class=\"enter\" tabindex=\"-1\" aria-hidden=\"true\">", asked);

        await Place(browser, $"/transacties/anders/{payment}", ("Pick", $"{insurance}"));

        Assert.Contains("<b class=\"person\">Sam</b><span>Insurance</span><small>Motorcycle</small>", await Get(browser, "/transacties"));
    }

    [Fact]
    public async Task The_tab_of_the_person_who_paid_is_open()
    {
        var browser = await SignedIn();
        AddLine("joint", "Home", "Water");
        AddLine("Sam", "Motorcycle", "Insurance");
        Store.AddAccount(SamAccount, "Sam", AccountKind.Joint, "Sam");
        Add(-30m, SamAccount);

        var asked = await Get(browser, Questions);

        Assert.Contains("<a href=\"#tab-1\" class=\"on\">Sam <small>1</small></a>", asked);
        Assert.Contains("<div class=\"panel on\" id=\"tab-1\">", asked);
    }

    [Fact]
    public async Task The_tab_of_the_person_on_the_other_side_of_a_joint_payment_is_open()
    {
        var browser = await SignedIn();
        AddLine("joint", "Home", "Water");
        AddLine("Sam", "Motorcycle", "Insurance");
        Store.AddAccount(SamAccount, "Sam", AccountKind.Joint, "Sam");
        var payment = Add(-30m, counter: SamAccount);

        var asked = await Get(browser, $"/transacties/anders/{payment}");

        Assert.Contains("<a href=\"#tab-1\" class=\"on\">Sam <small>1</small></a>", asked);
    }

    [Fact]
    public async Task At_most_three_lines_fit_best()
    {
        var browser = await SignedIn();
        foreach (var name in new[] { "Water", "Sewer", "Gas", "Power" })
            AddLine("joint", "Home", name);
        Add(-10m);

        var asked = await Get(browser, Questions);

        Assert.Equal(3, Regex.Matches(asked, "<button class=\"pick1 fit").Count);
    }

    [Fact]
    public async Task A_deposit_button_takes_one_of_the_three_places_that_fit_best()
    {
        var browser = await SignedIn();
        const string kim = "NL00TEST0000000009";
        Store.AddAccount(Shop, "Joint", AccountKind.Joint, "joint");
        _host.Services.GetRequiredService<BudgetStore>().AddIncome(new Income("Kim", 3000, null), User);
        Store.KeepPersonAccount(kim, "Kim", User);
        foreach (var name in new[] { "Water", "Sewer", "Gas", "Power" })
            AddLine("joint", "Home", name);
        var payment = Store.Import(
            [new BankTransaction(Shop, "T1", new(2026, 12, 2), 10m, kim, "Kim Voorbeeld", "Overboeking", "Deposit", null, null)],
            "knab.csv", User).Added.Single().Id;

        var asked = await Get(browser, $"{Questions}?vraag={payment}");

        Assert.Single(Regex.Matches(asked, "<button class=\"pick1 fit deposit\""));
        Assert.Equal(3, Regex.Matches(asked, "<button class=\"pick1 fit").Count);
    }

    [Fact]
    public async Task The_list_of_parts_is_open_when_the_payment_is_on_one_part()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        AddLine("joint", "Home", "Mortgage", "Repayment");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(interest, -30m)]), new PlacedBy.Person(User));

        var page = await Get(browser, $"/transacties/anders/{payment}");

        Assert.Contains("<details open=\"open\">", page);
    }

    [Fact]
    public async Task A_bill_with_each_line_as_a_part_does_not_say_that_there_are_no_lines()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);

        var added = await Read(await Place(browser, $"/transacties/rekening/{payment}", ("Add", $"{water}")));

        Assert.Contains("Each budget line is a part of this bill already.", added);
        Assert.DoesNotContain("There are no budget lines yet.", added);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_after_the_earlier_rule_is_removed_says_so_and_changes_nothing(bool backToQuestions)
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var sewer = AddLine("joint", "Home", "Sewer");
        var old = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(old));
        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Pick", $"{sewer}"));
        var undo = UndoForm().Match(await Get(browser, saved.Headers.Location!.ToString())).Groups[1].Value;
        Store.RemoveRule(old, backToQuestions);

        var refused = await TemporaryHost.Submit(browser, "/transacties", undo);

        Assert.Contains("Not undone: the rule that placed this payment before is removed. Nothing is changed.",
            await Get(browser, refused.Headers.Location!.ToString()));
        Assert.Equal(sewer, Store.Payments().Single().Parts.Single().LineId);
    }

    [Fact]
    public async Task One_press_saves_a_whole_line_and_leaves_a_typed_reason_alone()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Person(User));

        await Place(browser, $"/transacties/anders/{payment}",
            ("Pick", $"{interest},{repayment}"), ("Other", "else"), ("Reason", "cadeau"));

        Assert.Equal([interest, repayment], Store.Payments().Single().Parts.Select(part => part.LineId!.Value).Order());
    }

    [Fact]
    public async Task More_lines_turns_the_buttons_into_choices_and_saves_nothing_yet()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);

        var response = await Place(browser, $"/transacties/anders/{payment}", ("More", "true"));
        var page = await Read(response);

        Assert.Contains($"<input type=\"checkbox\" name=\"Lines\" value=\"{water}\"", page);
        Assert.Empty(Store.Payments().Single().Parts);
    }

    [Fact]
    public async Task Undo_puts_a_payment_back_where_it_was_and_takes_the_new_rule_away()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var sewer = AddLine("joint", "Home", "Sewer");
        var old = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(old));
        var before = Store.Payments().Single().Parts;

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Pick", $"{sewer}"), ("Always", "true"));
        var notice = await Get(browser, saved.Headers.Location!.ToString());
        var undo = UndoForm().Match(notice).Groups[1].Value;
        var undone = await TemporaryHost.Submit(browser, "/transacties", undo);
        var after = await Get(browser, undone.Headers.Location!.ToString());

        Assert.Contains("Undone: the payment is placed as before.", after);
        Assert.Equal(before, Store.Payments().Single().Parts);
        var rule = Assert.Single(Rules.All());
        Assert.Equal((old, new RuleTarget.Lines([water]).Ids.Single()), (rule.Id, ((RuleTarget.Lines)rule.Target).Ids.Single()));
    }

    [Fact]
    public async Task Undo_of_a_payment_that_changed_after_it_says_so_and_changes_nothing()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);
        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Pick", $"{water}"));
        var undo = UndoForm().Match(await Get(browser, saved.Headers.Location!.ToString())).Groups[1].Value;
        Store.Place(payment, new Placement.Outside("feest"), new PlacedBy.Person(User));

        var refused = await TemporaryHost.Submit(browser, "/transacties", undo);

        Assert.Contains("Not undone: somebody changed this payment after it. Nothing is changed.",
            await Get(browser, refused.Headers.Location!.ToString()));
        Assert.Equal("feest", Store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public async Task The_filter_chooses_a_line_with_all_its_parts()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(interest, -10m), (repayment, -20m)]), new PlacedBy.Person(User));

        var all = await Get(browser, "/transacties");
        var filtered = await Get(browser, $"/transacties?regel={interest},{repayment}");

        Assert.Matches($"<button class=\"pick1\" name=\"regel\" value=\"{interest},{repayment}\"", all);
        Assert.DoesNotContain("<select name=\"regel\">", all);
        Assert.Contains("1 payment on Home · Mortgage, all 2 parts", filtered);
        Assert.Contains($"href=\"/transacties?regel={interest},{repayment}&toon=te-doen\"", filtered);
        Assert.Contains("Total € 30,00", filtered.Replace("-€", "€"));
    }

    [Fact]
    public async Task The_total_of_a_whole_line_is_the_sum_of_the_totals_of_its_parts()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        const string pot = "NL00TEST0000000011";
        var account = Store.AddAccount(pot, "Pot", AccountKind.Pot, "joint");
        Store.SetPurpose(account, new AccountPurpose(account, [interest, repayment]), User);
        const string joint = "NL00TEST0000000012";
        Store.AddAccount(joint, "Joint", AccountKind.Joint, "joint");
        var payment = Add(-30m, joint, pot);
        Store.Place(payment, new Placement.Transfer(account), new PlacedBy.Person(User));

        var whole = await Get(browser, $"/transacties?regel={interest},{repayment}");
        var first = await Get(browser, $"/transacties?regel={interest}");
        var second = await Get(browser, $"/transacties?regel={repayment}");

        Assert.Contains("Total € 30,00", whole.Replace("-€", "€"));
        Assert.Contains("Paid € 15,00", first);
        Assert.Contains("Paid € 15,00", second);
    }

    [Fact]
    public async Task One_press_moves_a_payment_from_a_whole_line_to_another_line()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(interest, -10m), (repayment, -20m)]), new PlacedBy.Person(User));
        var page = $"/transacties/anders/{payment}";

        var asked = await Get(browser, page);

        Assert.DoesNotContain("type=\"checkbox\" name=\"Whole\"", asked);
        Assert.Contains($"<button class=\"pick1 on\" name=\"Pick\" value=\"{interest},{repayment}\"", asked);
        Assert.Contains($"<button class=\"pick1\" name=\"Pick\" value=\"{interest}\"", asked);
        Assert.Matches("<div class=\"savebar\" hidden", asked);

        await Place(browser, page, ("Current", $"{interest}"), ("Current", $"{repayment}"), ("Pick", $"{water}"));

        Assert.Equal(water, Store.Payments().Single().Parts.Single().LineId);
    }

    [Fact]
    public async Task The_name_of_a_personal_line_has_the_person_before_it()
    {
        var browser = await SignedIn();
        AddLine("joint", "Home", "Insurance");
        AddLine("Sam", "Motorcycle", "Insurance");
        Add(-30m);

        var asked = await Get(browser, Questions);

        Assert.Contains("data-name=\"Insurance\"", asked);
        Assert.Contains("data-name=\"Sam · Insurance\"", asked);
    }

    [Fact]
    public async Task One_press_is_enough_so_the_bar_comes_with_more_lines_or_a_refused_answer()
    {
        var browser = await SignedIn();
        AddLine("joint", "Home", "Water");
        var payment = Add(-30m);
        var page = $"/transacties/anders/{payment}";

        var asked = await Get(browser, page);
        var several = await Read(await Place(browser, page, ("More", "true")));
        var refused = await Read(await Place(browser, page, ("Other", "else")));

        Assert.Contains("<div class=\"savebar\" hidden", asked);
        Assert.Contains("<div class=\"savebar\">", several);
        Assert.Contains("<div class=\"savebar\">", refused);
    }

    [Fact]
    public async Task Undo_sends_the_other_payments_of_a_new_rule_back_to_the_questions()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var first = Add(-30m);
        Add(-45m);

        var saved = await Place(browser, $"/transacties/anders/{first}", ("Pick", $"{water}"), ("Always", "true"));
        Assert.All(Store.Payments(), payment => Assert.Equal(water, payment.Parts.Single().LineId));
        var undo = UndoForm().Match(await Get(browser, saved.Headers.Location!.ToString())).Groups[1].Value;
        await TemporaryHost.Submit(browser, "/transacties", undo);

        Assert.All(Store.Payments(), payment => Assert.Empty(payment.Parts));
        Assert.Empty(Rules.All());
    }

    [Fact]
    public async Task One_press_on_a_line_with_parts_adds_each_part_to_the_bill()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        var payment = Add(-30m);
        var page = $"/transacties/rekening/{payment}";

        var added = await Read(await Place(browser, page, ("Add", $"{interest},{repayment}")));

        Assert.Contains($"name=\"Lines\" value=\"{interest}\"", added);
        Assert.Contains($"name=\"Lines\" value=\"{repayment}\"", added);
    }

    [Fact]
    public async Task A_chosen_reason_replaces_the_current_line_when_the_form_is_sent_without_script()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));
        var page = $"/transacties/anders/{payment}";
        var current = CurrentLine().Match(await browser.GetStringAsync(page));

        await Place(browser, page, (current.Groups[1].Value, current.Groups[2].Value), ("Other", "Paid back to us"));

        Assert.Equal("Paid back to us", Store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public async Task Saving_the_form_with_nothing_else_chosen_keeps_the_current_line()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Person(User));
        var page = $"/transacties/anders/{payment}";
        var current = CurrentLine().Match(await browser.GetStringAsync(page));

        var saved = await Place(browser, page, (current.Groups[1].Value, current.Groups[2].Value));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(water, Store.Payments().Single().Parts.Single().LineId);
    }

    [Fact]
    public async Task A_payment_that_belonged_together_with_another_one_gets_no_undo()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);
        _host.Services.GetRequiredService<SettlementStore>().PaidFor(payment, "Kim", User);

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Pick", $"{water}"));
        var notice = await Get(browser, saved.Headers.Location!.ToString());

        Assert.Contains("It is now on: Home · Water.", notice);
        Assert.DoesNotContain("handler=Undo", notice);
    }

    [Fact]
    public async Task One_press_on_the_deposit_button_saves_the_deposit_of_that_person()
    {
        var browser = await SignedIn();
        const string kim = "NL00TEST0000000009";
        Store.AddAccount(Shop, "Joint", AccountKind.Joint, "joint");
        _host.Services.GetRequiredService<BudgetStore>().AddIncome(new Income("Kim", 3000, null), User);
        Store.KeepPersonAccount(kim, "Kim", User);
        var payment = Store.Import(
            [new BankTransaction(Shop, "T1", new(2026, 12, 2), 600m, kim, "Kim Voorbeeld", "Overboeking", "Deposit", null, null)],
            "knab.csv", User).Added.Single().Id;
        var page = $"{Questions}?vraag={payment}";
        var pick = DepositButton().Match(await Get(browser, page)).Groups[1].Value;

        await TemporaryHost.Submit(browser, page, Questions, ("ids", $"{payment}"), ("Pick", pick));

        Assert.Equal("Kim", Store.Payments().Single().Parts.Single().DepositPerson);
    }

    [Fact]
    public async Task A_line_with_parts_on_a_new_part_of_a_bill_gets_the_budgeted_amounts()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        var payment = Add(-30m);
        var page = $"/transacties/rekening/{payment}";

        var added = await Read(await Place(browser, page, ("New", "true"), ("Add", $"{interest},{repayment}")));

        Assert.Contains($"name=\"Amounts[{interest}]\" value=\"10,00\"", added);
        Assert.Contains($"name=\"Amounts[{repayment}]\" value=\"10,00\"", added);
    }

    [Fact]
    public async Task A_personal_line_paid_through_joint_has_one_box_when_more_lines_are_chosen()
    {
        var browser = await SignedIn();
        var phone = _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("Sam", "Phone", "Subscription", null, LineKind.Bill,
                new AmountVersion(10m, Rhythm.Monthly, null), ThroughJoint: true), User);
        var payment = Add(-30m);

        var page = await Read(await Place(browser, $"/transacties/anders/{payment}", ("More", "true")));

        Assert.Single(Regex.Matches(page, $"<input type=\"checkbox\" name=\"Lines\" value=\"{phone}\""));
    }

    [Fact]
    public async Task The_filter_counts_the_stopped_parts_of_a_whole_line_and_says_which_stopped()
    {
        var browser = await SignedIn();
        var interest = AddLine("joint", "Home", "Mortgage", "Interest");
        var repayment = AddLine("joint", "Home", "Mortgage", "Repayment");
        var insurance = AddLine("joint", "Home", "Mortgage", "Insurance");
        var payment = Add(-30m);
        Store.Place(payment, new Placement.OnLines([(interest, -10m), (insurance, -20m)]), new PlacedBy.Person(User));
        _host.Services.GetRequiredService<BudgetStore>().StopLine(insurance, new DateOnly(2026, 12, 15), User);
        var whole = $"{insurance},{interest},{repayment}";

        var filtered = await Get(browser, $"/transacties?regel={whole}");

        Assert.Matches($"<button class=\"pick1 on\" name=\"regel\" value=\"{whole}\"[^>]*><span>Mortgage, all 3 parts</span><small class=\"found-only\">", filtered);
        Assert.Matches($"name=\"regel\" value=\"{insurance}\"[^>]*><span>Insurance</span><small class=\"stopped\">stopped 15 December 2026</small>", filtered);
        Assert.Contains("Total € 30,00", filtered.Replace("-€", "€"));
    }

    [Fact]
    public async Task More_lines_on_the_question_page_turns_the_buttons_into_choices_and_saves_nothing()
    {
        var browser = await SignedIn();
        var water = AddLine("joint", "Home", "Water");
        var payment = Add(-30m);

        var response = await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{payment}"), ("More", "true"));
        var page = await Read(response);

        Assert.Contains($"<input type=\"checkbox\" name=\"Lines\" value=\"{water}\"", page);
        Assert.Empty(Store.Payments().Single().Parts);
    }

    [Fact]
    public async Task A_household_with_only_personal_lines_opens_the_tab_of_a_person()
    {
        var browser = await SignedIn();
        AddLine("Sam", "Motorcycle", "Insurance");
        Add(-30m);

        var asked = await Get(browser, Questions);
        var list = await Get(browser, "/transacties");

        Assert.Contains("<a href=\"#tab-1\" class=\"on\">Sam <small>1</small></a>", asked);
        Assert.Contains("<a href=\"#tab-1\" class=\"on\">Sam <small>1</small></a>", list);
    }

    [Fact]
    public async Task Without_a_line_that_fits_the_heading_asks_for_a_budget_line()
    {
        var browser = await SignedIn();
        Add(-30m);

        var asked = await Get(browser, Questions);

        Assert.Contains("<h2>Choose a budget line</h2>", asked);
        Assert.DoesNotContain("Or choose", asked);
    }

    private long AddLine(string owner, string group, string name, string? part = null) =>
        _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine(owner, group, name, part, LineKind.Bill, new AmountVersion(10m, Rhythm.Monthly, null)), User);

    private long Add(decimal amount, string account = Bills, string counter = Shop)
    {
        if (Store.Accounts().All(known => known.Number != account))
            Store.AddAccount(account, "Lasten", AccountKind.Bills, "joint");

        var row = new BankTransaction(account, Guid.NewGuid().ToString("N"), new(2026, 12, 1), amount, counter,
            "Gemeente Voorbeeld", "Incasso", "Termijn", null, null);
        return Store.Import([row], "knab.csv", User).Added.Single().Id;
    }

    private static async Task<string> Get(HttpClient browser, string url) => await Read(await browser.GetAsync(url));

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> Place(
        HttpClient browser, string url, params (string Name, string Value)[] fields)
    {
        var html = await browser.GetStringAsync(url);
        var seen = WebUtility.HtmlDecode(Seen().Match(html).Groups[1].Value);
        return await TemporaryHost.Submit(browser, url, url, [.. fields, ("seen", seen)]);
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex("<input type=\"hidden\" class=\"current\" name=\"([^\"]*)\" value=\"([^\"]*)\"")]
    private static partial Regex CurrentLine();

    [GeneratedRegex("name=\"Pick\" value=\"(other:deposit:Kim)\"")]
    private static partial Regex DepositButton();

    [GeneratedRegex("name=\"seen\" value=\"([^\"]*)\"")]
    private static partial Regex Seen();

    [GeneratedRegex("action=\"([^\"]*handler=Undo[^\"]*)\"")]
    private static partial Regex UndoForm();
}
