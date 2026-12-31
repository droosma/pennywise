using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class MovedPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/samen";
    private const string ImportPage = "/transacties/inlezen";
    private const string Joint = "NL00TEST0123456789";
    private const string Savings = "1000001";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private int _references;

    public MovedPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private SettlementStore Settlement => _host.Services.GetRequiredService<SettlementStore>();

    [Fact]
    public async Task A_payment_with_saved_money_gets_its_line_and_the_other_one_is_a_transfer()
    {
        var browser = await Start();
        var vet = Line("Pets", "Vet");
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));

        var listed = await Get(browser);
        var text = WebUtility.HtmlDecode(listed);

        Assert.Contains("<h2>Moved between your accounts</h2>", text);
        Assert.Contains("The transfer is clear. What was the other payment for?", text);
        Assert.Contains("<strong>What was it for?</strong>", text);
        Assert.Contains(">Not in the budget</button>", text);
        Assert.DoesNotContain("value=\"yes\"", listed);
        Assert.Single(Store.Unplaced(), payment => payment.Transaction.Amount == -88m);
        Assert.Empty(Settlement.Answered());
        Assert.Equal($"lines:{vet}", Buttons(listed)[0]);

        var saved = await Choose(browser, listed, $"lines:{vet}");

        Assert.Contains("</bdi>: Pets · Vet</p>", WebUtility.HtmlDecode(saved));
        var paid = Payment(-88m);
        Assert.Equal((vet, -88m), Assert.Single(paid.Parts.Select(part => (part.LineId!.Value, part.Amount))));
        Assert.NotNull(Assert.Single(Payment(88m).Parts).OtherAccountId);
        Assert.Empty(Settlement.Answered());
        Assert.Empty(Store.Unplaced());
        Assert.Contains("<p>Paid with money from Pets savings</p>",
            await Read(browser, $"/transacties/anders/{paid.Id}"));
        var line = await Read(browser, $"/budget/regel/{vet}");
        Assert.Matches("<span>Paid</span><strong><a[^>]*>€ 88,00<", line);
    }

    [Fact]
    public async Task Undo_brings_the_question_back()
    {
        var browser = await Start();
        var vet = Line("Pets", "Vet");
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));
        var saved = await Choose(browser, await Get(browser), $"lines:{vet}");

        var undone = await TogetherForms.Undo(browser, saved, "Vet");

        Assert.Contains("What was it for?", undone);
        Assert.Empty(Payment(-88m).Parts);
        Assert.Empty(Store.Linked());
    }

    [Fact]
    public async Task Not_in_the_budget_is_outside_the_budget_only_because_the_user_said_so()
    {
        var browser = await Start();
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));
        var listed = await Get(browser);
        await Get(browser);

        Assert.Empty(Payment(-88m).Parts);

        var saved = await Choose(browser, listed, "outside");

        Assert.Contains(": not in the budget</p>", saved);
        Assert.Equal("Paid from Pets savings", Assert.Single(Payment(-88m).Parts).Reason);
        Assert.NotNull(Assert.Single(Payment(88m).Parts).OtherAccountId);
        Assert.DoesNotContain("What was it for?", await Get(browser));
    }

    [Theory]
    [InlineData("FromPot", "88,00")]
    [InlineData("PassedOn", "300,00")]
    public async Task An_earlier_answer_is_asked_once_and_changes_only_with_an_answer(string kind, string amount)
    {
        var with = Enum.Parse<PaidWith>(kind);
        var browser = await Start();
        var line = Line("Home", "Power and gas");
        await SettledBefore(browser, with, amount);
        var before = Parts();

        var listed = await Get(browser);
        var text = WebUtility.HtmlDecode(listed);

        Assert.Contains("<h2>What was this for?</h2>", text);
        Assert.Equal(before, Parts());

        var kept = await Choose(browser, listed, "outside");

        Assert.Contains(": not in the budget</p>", kept);
        Assert.Equal(before, Parts());
        Assert.DoesNotContain("What was this for?", await Get(browser));

        var undone = await TogetherForms.Undo(browser, kept, "");
        Assert.Contains("What was this for?", undone);
        var placed = await Choose(browser, undone, $"lines:{line}");

        var asked = Store.Payments().Single(payment => payment.Parts.Any(part => part.LineId == line));
        Assert.Equal(with == PaidWith.FromPot ? -88m : 300m, asked.Transaction.Amount);
        Assert.NotNull(Assert.Single(Payment(-asked.Transaction.Amount).Parts).OtherAccountId);
        Assert.DoesNotContain("What was this for?", await Get(browser));

        await TogetherForms.Undo(browser, placed, "");
        Assert.Equal(before, Parts());
    }

    [Fact]
    public async Task Two_costs_paid_with_one_transfer_can_be_undone_in_the_order_they_were_answered()
    {
        var browser = await Start(savingsAccountKnown: false);
        var vet = Line("Pets", "Vet", LineKind.Saving);
        await Import(browser, Out("01-03-2026", "60,00", "Vet"), Out("01-03-2026", "40,00", "Groomer"),
            FromSavings("01-03-2026", "100,00"));
        Store.AddAccount(Savings, "Pets savings", AccountKind.Pot, "joint");
        Assert.Empty(Payment(100m).Parts);
        var account = Store.Accounts().Single(own => own.Number == Savings).Id;
        var first = await Choose(browser, await Get(browser), $"lines:{vet}");
        Assert.Matches("<span>Used</span><strong><a[^>]*>€ (60|40),00<", await Read(browser, $"/budget/regel/{vet}"));
        var second = await Choose(browser, first, $"lines:{vet}");
        Assert.Equal(account, Assert.Single(Payment(100m).Parts).OtherAccountId);

        var one = await TogetherForms.Undo(browser, second, "Vet");

        Assert.DoesNotContain("Not undone", one);
        Assert.NotNull(Assert.Single(Payment(100m).Parts).OtherAccountId);

        var both = await TogetherForms.Undo(browser, one, "Groomer");

        Assert.DoesNotContain("Not undone", both);
        Assert.Empty(Payment(-60m).Parts);
        Assert.Empty(Payment(-40m).Parts);
        Assert.Empty(Payment(100m).Parts);
        Assert.Empty(Store.Linked());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_earlier_answers_that_share_a_transfer_can_be_undone_in_both_orders(bool outsideFirst)
    {
        var browser = await Start(savingsAccountKnown: false);
        var vet = Line("Pets", "Vet");
        await Import(browser, Out("01-03-2026", "60,00", "Vet"), Out("01-03-2026", "40,00", "Groomer"),
            FromSavings("01-03-2026", "100,00"));
        var account = Store.AddAccount(Savings, "Pets savings", AccountKind.Pot, "joint");
        var members = Store.Payments()
            .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
            .ToList();
        var first = members.First(member => member.Transaction.Amount < 0);
        Settlement.Settle(
            [new Together(first, members.Where(member => member.Id != first.Id).ToList(), PaidWith.PaidBack, null, 0m)],
            User);
        var before = Parts();
        Assert.Null(Assert.Single(Payment(100m).Parts).OtherAccountId);
        var outside = await Choose(browser, await Get(browser), "outside");
        var placed = await Choose(browser, outside, $"lines:{vet}");
        Assert.Equal(account, Assert.Single(Payment(100m).Parts).OtherAccountId);
        string[] order = outsideFirst ? ["Vet", "Groomer"] : ["Groomer", "Vet"];

        var one = await TogetherForms.Undo(browser, placed, order[0]);

        Assert.DoesNotContain("Not undone", one);
        Assert.Equal(account, Assert.Single(Payment(100m).Parts).OtherAccountId);

        var both = await TogetherForms.Undo(browser, one, order[1]);

        Assert.DoesNotContain("Not undone", both);
        Assert.Equal(before, Parts());
        Assert.Empty(Store.Linked());
    }

    [Fact]
    public async Task A_rule_for_outside_the_budget_does_not_name_the_savings_of_this_payment()
    {
        var browser = await Start();
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));

        await Choose(browser, await Get(browser), "outside", always: true);
        await Import(browser, Out("01-04-2026", "54,00", "Vet"));

        Assert.Equal("Paid from Pets savings", Assert.Single(Payment(-88m).Parts).Reason);
        Assert.Equal("Not in the budget", Assert.Single(Payment(-54m).Parts).Reason);
    }

    [Fact]
    public async Task The_next_payment_to_the_same_party_gets_the_line_by_its_rule()
    {
        var browser = await Start();
        var vet = Line("Pets", "Vet");
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));
        var saved = await Choose(browser, await Get(browser), $"lines:{vet}", always: true);

        Assert.Contains("From now on this is done by itself", saved);

        await Import(browser, Out("01-04-2026", "54,00", "Vet"), FromSavings("01-04-2026", "54,00"));

        Assert.Equal(vet, Assert.Single(Payment(-54m).Parts).LineId);
        Assert.NotNull(Assert.Single(Payment(54m).Parts).OtherAccountId);
        Assert.Equal(142m, -Store.Payments().SelectMany(payment => payment.Parts)
            .Where(part => part.LineId == vet).Sum(part => part.Amount));
    }

    [Fact]
    public async Task Money_that_came_in_and_was_moved_to_savings_lowers_the_cost_it_pays_back()
    {
        var browser = await Start();
        var power = Line("Home", "Power and gas");
        Line("Home", "Water");
        await Import(browser, In("01-03-2026", "300,00", "Employer power"), ToSavings("03-03-2026", "300,00"));

        var listed = await Get(browser);

        Assert.Equal($"lines:{power}", Buttons(listed)[0]);
        await Choose(browser, listed, $"lines:{power}");

        Assert.Equal((power, 300m), Assert.Single(Payment(300m).Parts.Select(part => (part.LineId!.Value, part.Amount))));
        Assert.NotNull(Assert.Single(Payment(-300m).Parts).OtherAccountId);
        Assert.Matches("<span>Came back</span><strong><a[^>]*>€ 300,00<", await Read(browser, $"/budget/regel/{power}"));
        Assert.Contains("<p>Moved to Pets savings</p>",
            await Read(browser, $"/transacties/anders/{Payment(300m).Id}"));
    }

    [Fact]
    public async Task A_tax_refund_that_is_moved_to_savings_gets_the_refund_line()
    {
        var browser = await Start();
        var refund = Line("Taxes", "Income tax", LineKind.Refund);
        await Import(browser, In("01-03-2026", "640,00", "Tax office"), ToSavings("03-03-2026", "640,00"));

        var listed = await Get(browser);

        Assert.Equal($"lines:{refund}", Buttons(listed)[0]);
        await Choose(browser, listed, $"lines:{refund}");
        Assert.Equal(refund, Assert.Single(Payment(640m).Parts).LineId);
    }

    [Fact]
    public async Task A_gift_that_is_moved_to_savings_can_stay_out_of_the_budget()
    {
        var browser = await Start();
        await Import(browser, In("01-03-2026", "50,00", "Grandma"), ToSavings("02-03-2026", "50,00"));

        await Choose(browser, await Get(browser), "outside");

        Assert.Equal("Moved to Pets savings", Assert.Single(Payment(50m).Parts).Reason);
        Assert.NotNull(Assert.Single(Payment(-50m).Parts).OtherAccountId);
    }

    [Fact]
    public async Task An_answer_from_another_window_says_so_and_changes_nothing()
    {
        var browser = await Start();
        var vet = Line("Pets", "Vet");
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));
        var one = await Get(browser);
        var other = await Get(browser);
        await Choose(browser, one, $"lines:{vet}");

        var late = await Choose(browser, other, "outside");

        Assert.Contains("answered already. Nothing is changed.", late);
        Assert.Equal(vet, Assert.Single(Payment(-88m).Parts).LineId);
    }

    [Fact]
    public async Task The_question_page_sends_a_moved_payment_to_its_pair()
    {
        var browser = await Start();
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));

        var asked = await Read(browser, $"/transacties/vragen?vraag={Payment(-88m).Id}");

        Assert.Contains("This money moved between your accounts.", asked);
        Assert.DoesNotContain("value=\"yes\"", asked);
    }

    [Fact]
    public async Task Money_of_a_person_that_was_moved_to_savings_can_be_their_monthly_deposit()
    {
        var browser = await Start();
        Budget.AddIncome(new Income("Noor", 3000m, null), User);
        await Import(browser, In("01-03-2026", "137,00", "Noor"), ToSavings("02-03-2026", "137,00"));

        var listed = await Get(browser);
        Assert.Contains("deposit:Noor", Buttons(listed));
        var saved = await Choose(browser, listed, "deposit:Noor");

        Assert.Contains(": monthly deposit of Noor</p>", saved);
        Assert.Equal("Noor", Assert.Single(Payment(137m).Parts).DepositPerson);
    }

    [Fact]
    public async Task Undo_after_somebody_changed_the_payment_says_so_and_changes_nothing()
    {
        var browser = await Start();
        var vet = Line("Pets", "Vet");
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));
        var saved = await Choose(browser, await Get(browser), $"lines:{vet}");
        Store.Place(Payment(-88m).Id, new Placement.Outside("gift"), new PlacedBy.Person(User));

        var refused = await TogetherForms.Undo(browser, saved, "Vet");

        Assert.Contains("Not undone: somebody changed this payment after it. Nothing is changed.", refused);
        Assert.Equal("gift", Assert.Single(Payment(-88m).Parts).Reason);
    }

    [Theory]
    [InlineData("lines:999", false)]
    [InlineData("outside", true)]
    public async Task A_choice_from_an_old_page_says_so_and_changes_nothing(string choice, bool forgotten)
    {
        var browser = await Start();
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));
        var listed = await Get(browser);
        if (forgotten)
            listed = Regex.Replace(listed, "name=\"visit\" value=\"[^\"]*\"", "name=\"visit\" value=\"gone\"");

        var refused = await Choose(browser, listed, choice);

        Assert.Contains("This page is old, so nothing is changed. Try again.", refused);
        Assert.Empty(Payment(-88m).Parts);
    }

    private async Task SettledBefore(HttpClient browser, PaidWith with, string amount)
    {
        await Import(browser, with == PaidWith.FromPot
            ? [Out("01-03-2026", amount, "Vet"), FromSavings("01-03-2026", amount)]
            : [In("01-03-2026", amount, "Employer"), ToSavings("03-03-2026", amount)]);
        var account = Store.Accounts().Single(own => own.Number == Savings).Id;
        var members = Store.Payments()
            .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
            .ToList();
        var first = members.Single(member => member.Transaction.CounterAccount != Savings);
        Settlement.Settle([new Together(first, members.Where(member => member.Id != first.Id).ToList(), with, account, 0m)], User);
    }

    private string Parts() => string.Join('|', Store.Payments().SelectMany(payment => payment.Parts));

    private Payment Payment(decimal amount) => Store.Payments().Single(payment => payment.Transaction.Amount == amount);

    [Fact]
    public async Task Another_line_is_chosen_by_person_first_and_one_press_saves()
    {
        var browser = await Start();
        var insurance = Budget.AddLine(new NewLine("Sam", "Motorcycle", "Insurance", null, LineKind.Bill,
            new AmountVersion(900m, Rhythm.Yearly, null)), User);
        await Import(browser, Out("01-03-2026", "88,00", "Vet"), FromSavings("01-03-2026", "88,00"));

        var listed = await Get(browser);

        Assert.Matches("<a href=\"#q0-tab-1\" class=\"on\">Sam <small>1</small></a>", listed);
        Assert.Matches(
            $"<button class=\"pick1\" name=\"line\" value=\"{insurance}\"[^>]*><b class=\"person found-only\">Sam</b><span>Insurance</span>",
            listed);
        Assert.DoesNotContain("Motorcycle · Sam", WebUtility.HtmlDecode(listed));

        var form = Regex.Match(listed, "<form class=\"for\"[^>]*>.*?</form>", RegexOptions.Singleline).Value;
        await TemporaryHost.Submit(browser, Page, $"{Page}?handler=For",
            ("visit", Regex.Match(form, "name=\"visit\" value=\"([^\"]*)\"").Groups[1].Value),
            ("item", Regex.Match(form, "name=\"item\" value=\"([^\"]*)\"").Groups[1].Value),
            ("line", $"{insurance}"));

        Assert.Equal(insurance, Assert.Single(Payment(-88m).Parts).LineId);
    }

    private long Line(string group, string name, LineKind kind = LineKind.Bill) => Budget.AddLine(
        new NewLine("joint", group, name, null, kind, new AmountVersion(900m, Rhythm.Yearly, null)), User);

    private static List<string> Buttons(string page) => Regex
        .Matches(page, "<button class=\"plain[^\"]*\" name=\"choice\" value=\"(?<value>[^\"]*)\"")
        .Select(button => button.Groups["value"].Value)
        .ToList();

    private static async Task<string> Choose(HttpClient browser, string page, string choice, bool always = false)
    {
        var form = Regex.Match(page, "<form class=\"for\"[^>]*>.*?</form>", RegexOptions.Singleline).Value;
        List<(string, string)> fields =
        [
            ("visit", Regex.Match(form, "name=\"visit\" value=\"([^\"]*)\"").Groups[1].Value),
            ("item", Regex.Match(form, "name=\"item\" value=\"([^\"]*)\"").Groups[1].Value),
            ("choice", choice),
        ];
        if (always)
            fields.Add(("always", "true"));

        var response = await TemporaryHost.Submit(browser, Page, $"{Page}?handler=For", [.. fields]);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return (await browser.GetStringAsync(response.Headers.Location)).ReplaceLineEndings("\n");
    }

    private string Row(string date, string direction, string amount, string counter, string name) =>
        $"{Joint};{date};EUR;{direction};{amount};{counter};{name};Online bankieren;{name};;;R{++_references}";

    private string Out(string date, string amount, string name) =>
        Row(date, "Afschrijvingen", amount, $"NL00TEST{name.Length:0000000000}", name);

    private string In(string date, string amount, string name) =>
        Row(date, "Bijschrijvingen", amount, $"NL00TEST{name.Length:0000000000}", name);

    private string FromSavings(string date, string amount) =>
        Row(date, "Bijschrijvingen", amount, Savings, "Household");

    private string ToSavings(string date, string amount) =>
        Row(date, "Afschrijvingen", amount, Savings, "Household");

    private async Task<string> Import(HttpClient browser, params string[] rows)
    {
        var response = await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<string> Get(HttpClient browser) =>
        (await browser.GetStringAsync(Page)).ReplaceLineEndings("\n");

    private static async Task<string> Read(HttpClient browser, string page) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(page));

    private async Task<HttpClient> Start(bool savingsAccountKnown = true)
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Store.AddAccount(Joint, "Household", AccountKind.Joint, "joint");
        if (savingsAccountKnown)
            Store.AddAccount(Savings, "Pets savings", AccountKind.Pot, "joint");
        return browser;
    }
}
