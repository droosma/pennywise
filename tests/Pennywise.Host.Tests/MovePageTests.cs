using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class MovePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string JointNumber = "NL00TEST0123456789";
    private const string AccountsPage = "/transacties/rekeningen";

    private static readonly DateOnly Today = new(2026, 12, 31);

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();
    private long _joint;
    private long _savings;
    private long _power;
    private long _insurance;
    private int _payments;

    public MovePageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    [Fact]
    public async Task What_can_go_is_one_line_with_the_bills_behind_why()
    {
        var browser = await SignedIn();
        Balance(1500);

        var page = await Get(browser, "/");

        Assert.Contains("<h3>Can go to Bills savings: € 640,00</h3>", page);
        Assert.Contains("<summary>Why</summary>", page);
        Assert.Contains("Until the next deposit on 1 January 2027", page);
        Assert.Contains($"<a href=\"/transacties?regel={_power}\"><bdi>Power</bdi></a> <small>31 December 2026</small></span><span class=\"n diff\">− € 610<small>,00</small>", page);
    }

    [Fact]
    public async Task A_yearly_bill_without_a_transfer_gives_one_move_with_both_parts()
    {
        var browser = await SignedIn();
        Balance(1500);
        Balances.Add(new Balance(_savings, Today, 5000, User));
        YearlyBillPaid();

        var page = await Get(browser, "/");

        Assert.Contains("<h3>Can go to Bills savings: € 160,00</h3>", page);
        Assert.Contains("Can go</span><span class=\"n diff\">€ 640<small>,00</small>", page);
        Assert.Contains("May come back</span><span class=\"n diff\">€ 480<small>,00</small>", page);
        Assert.Contains($"<a href=\"/transacties?regel={_insurance}\"><bdi>Home insurance</bdi></a> <small>24 December 2026</small>", page);
    }

    [Fact]
    public async Task A_bill_to_come_back_that_is_larger_than_what_can_go_gives_a_move_from_the_savings()
    {
        var browser = await SignedIn();
        Balance(1020);
        Balances.Add(new Balance(_savings, Today, 5000, User));
        YearlyBillPaid();

        var page = await Get(browser, "/");

        Assert.Contains("<h3>May come back from Bills savings: € 320,00</h3>", page);
        Assert.DoesNotContain("Can go to", page);
    }

    [Fact]
    public async Task Money_that_is_missing_also_says_what_may_come_back()
    {
        var browser = await SignedIn();
        Balance(770);
        Balances.Add(new Balance(_savings, Today, 50, User));
        YearlyBillPaid();

        var page = await Get(browser, "/");

        Assert.Contains("<h3>€ 90,00 is missing until the next deposit</h3>", page);
        Assert.Contains("May come back from Bills savings: € 50,00", page);
    }

    [Fact]
    public async Task After_the_transfer_from_the_savings_the_bill_is_not_listed_any_more()
    {
        var browser = await SignedIn();
        Balance(1500);
        YearlyBillPaid();
        Pay(new(2026, 12, 26), 480, new Placement.Transfer(_savings));

        var page = await Get(browser, "/");

        Assert.Contains("<h3>Can go to Bills savings: € 640,00</h3>", page);
        Assert.DoesNotContain("May come back", page);
    }

    [Fact]
    public async Task An_old_balance_gives_a_question_and_no_amount()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_joint, Today.AddDays(-10), 1500, User));

        var page = await Get(browser, "/");

        Assert.Contains("<h3>What is on Joint account now?</h3>", page);
        Assert.Contains("It is known up to 21 December 2026.", page);
        Assert.Contains($"href=\"/rekeningen/saldi?rekening={_joint}\">Type the balance</a>", page);
        Assert.DoesNotContain("Can go to", page);
        Assert.DoesNotContain("May come back", page);
    }

    [Fact]
    public async Task Without_a_balance_of_the_joint_account_the_page_asks_for_one()
    {
        var browser = await SignedIn();

        var page = await Get(browser, "/");

        Assert.Contains("<h3>What is on Joint account now?</h3>", page);
        Assert.DoesNotContain("It is known up to", page);
    }

    [Fact]
    public async Task With_a_bill_to_come_back_and_no_balance_of_the_savings_the_page_asks_for_it()
    {
        var browser = await SignedIn();
        Balance(1500);
        YearlyBillPaid();

        var page = await Get(browser, "/");

        Assert.Contains("<h3>What is on Bills savings now?</h3>", page);
        Assert.Contains($"href=\"/rekeningen/saldi?rekening={_savings}\">Type the balance</a>", page);
        Assert.DoesNotContain("May come back", page);
    }

    [Fact]
    public async Task Too_little_money_says_what_is_missing()
    {
        var browser = await SignedIn();
        Balance(770);

        var page = await Get(browser, "/");

        Assert.Contains("<h3>€ 90,00 is missing until the next deposit</h3>", page);
    }

    [Fact]
    public async Task With_the_money_on_the_joint_account_nothing_is_said()
    {
        var browser = await SignedIn();
        Balance(1500);
        Transactions.ChooseBillsAccount(_joint);

        var page = await Get(browser, "/");

        Assert.DoesNotContain("Can go to", page);
        Assert.DoesNotContain("What is on Joint account", page);
    }

    [Fact]
    public async Task What_always_stays_is_set_at_the_joint_account()
    {
        var browser = await SignedIn();
        Balance(1500);

        var saved = await TemporaryHost.Submit(browser, AccountsPage, $"{AccountsPage}?handler=JointStays",
            ("id", $"{_joint}"), ("was", "250,00"), ("stays", "400,00"));

        Assert.Contains("Saved: € 400,00 always stays on the joint account.", await Get(browser, saved.Headers.Location!.OriginalString));
        Assert.Contains("<h3>Can go to Bills savings: € 490,00</h3>", await Get(browser, "/"));
    }

    [Theory]
    [InlineData("abc", "This is not an amount. Type for example 250,00.")]
    [InlineData("-5", "An amount cannot be below zero.")]
    public async Task A_wrong_amount_that_stays_is_refused_and_kept_in_the_field(string typed, string said)
    {
        var browser = await SignedIn();

        var response = await TemporaryHost.Submit(browser, AccountsPage, $"{AccountsPage}?handler=JointStays",
            ("id", $"{_joint}"), ("was", "250,00"), ("stays", typed));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains(said, page);
        Assert.Contains($"name=\"stays\" value=\"{typed}\"", page);
        Assert.Equal(250m, Balances.Stays);
    }

    [Fact]
    public async Task What_stays_is_not_saved_over_an_amount_that_somebody_else_saved()
    {
        var browser = await SignedIn();
        Balances.SetStays(300, Today);

        var response = await TemporaryHost.Submit(browser, AccountsPage, $"{AccountsPage}?handler=JointStays",
            ("id", $"{_joint}"), ("was", "250,00"), ("stays", "400,00"));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains("The amount was changed while you were busy, so nothing is saved.", page);
        Assert.Contains("name=\"stays\" value=\"300,00\"", page);
        Assert.Equal(300m, Balances.Stays);
    }

    [Fact]
    public async Task After_the_one_move_nothing_is_asked_again()
    {
        var browser = await SignedIn();
        Balance(1500);
        Balances.Add(new Balance(_savings, Today, 5000, User));
        YearlyBillPaid();
        Pay(Today, -160, new Placement.Transfer(_savings));
        Balance(1340);

        var page = await Get(browser, "/");

        Assert.DoesNotContain("Can go to", page);
        Assert.DoesNotContain("May come back", page);
    }

    [Fact]
    public async Task The_day_is_set_once_the_start_page_names_the_next_deposit_and_undo_takes_it_back()
    {
        var browser = await SignedIn();
        Balance(1500);

        var saved = await SetMonthStart(browser, "20");
        var page = await Get(browser, saved);

        Assert.Contains("The new month started on 18 December. The next one starts on 20 January.", page);
        Assert.Contains("<option value=\"20\" selected", page);
        Assert.Contains("Until the next deposit on 20 January 2027", await Get(browser, "/"));

        var history = await Get(browser, "/budget/geschiedenis");
        Assert.Contains("Household. The new month starts on day 1 → day 20", history);

        var change = Regex.Match(page, "name=\"change\" value=\"(\\d+)\"").Groups[1].Value;
        var undone = await TemporaryHost.Submit(browser, saved, "/budget/inleg?handler=Undo", ("change", change));
        page = await Get(browser, undone.Headers.Location!.OriginalString);

        Assert.Contains("The new month started on 1 December. The next one starts on 1 January.", page);
        Assert.Contains("<option value=\"1\" selected", page);
        Assert.Contains("Until the next deposit on 1 January 2027", await Get(browser, "/"));
        Assert.Equal(2, _host.Services.GetRequiredService<BudgetStore>().Changes()
            .Count(found => found.Kind == ChangeKind.MonthStartSet));
    }

    [Fact]
    public async Task The_last_day_is_a_day_too_and_saving_it_again_changes_nothing()
    {
        var browser = await SignedIn();

        var first = await Get(browser, await SetMonthStart(browser, "31"));
        var again = await Get(browser, await SetMonthStart(browser, "31"));

        Assert.Contains("The new month started on 31 December. The next one starts on 29 January.", first);
        Assert.Contains("Saved. Nothing changed.", again);
        Assert.Single(_host.Services.GetRequiredService<BudgetStore>().Changes(),
            found => found.Kind == ChangeKind.MonthStartSet);
    }

    [Theory]
    [InlineData("29")]
    [InlineData("0")]
    [InlineData("soon")]
    public async Task A_day_that_is_not_in_the_list_is_refused(string day)
    {
        var browser = await SignedIn();

        var page = await Get(browser, await SetMonthStart(browser, day));

        Assert.Contains("Choose a day from 1 to 28, or the last day. Nothing is changed.", page);
        Assert.True(_host.Services.GetRequiredService<BudgetStore>().Calendar().IsCalendar);
    }

    [Fact]
    public async Task Undo_of_a_day_that_was_changed_again_is_refused()
    {
        var browser = await SignedIn();
        var saved = await SetMonthStart(browser, "20");
        var change = Regex.Match(await Get(browser, saved), "name=\"change\" value=\"(\\d+)\"").Groups[1].Value;
        await SetMonthStart(browser, "25");

        var undone = await TemporaryHost.Submit(browser, "/budget/inleg", "/budget/inleg?handler=Undo", ("change", change));

        Assert.Contains("The day was changed again after this. Nothing is undone.",
            await Get(browser, undone.Headers.Location!.OriginalString));
        Assert.Equal(25, _host.Services.GetRequiredService<BudgetStore>().Calendar().Day);
    }

    [Fact]
    public async Task A_day_sent_with_an_expired_page_saves_nothing_and_says_so()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync("/budget/inleg", new FormUrlEncodedContent([KeyValuePair.Create("day", "20")]));

        Assert.Contains("The page had expired, so nothing is saved. Try again.",
            await Get(browser, response.Headers.Location!.OriginalString));
        Assert.True(_host.Services.GetRequiredService<BudgetStore>().Calendar().IsCalendar);
    }

    [Fact]
    public async Task The_headings_of_the_list_and_the_timeline_name_the_period_and_add_up_its_payments()
    {
        var browser = await SignedIn();
        Pay(new(2026, 12, 17), -10, new Placement.OnLines([(_power, -10m)]));
        Pay(new(2026, 12, 18), -20, new Placement.OnLines([(_power, -20m)]));
        Pay(new(2026, 12, 30), -30, new Placement.OnLines([(_power, -30m)]));
        await SetMonthStart(browser, "20");

        var list = await Get(browser, "/transacties");
        var timeline = await Get(browser, "/transacties/tijdlijn");

        Assert.Contains("<h2>January 2027, from 18 December<span class=\"n\">− € 50<small>,00</small></span>", list);
        Assert.Contains("<h2>December 2026, from 20 November<span class=\"n\">− € 10<small>,00</small></span>", list);
        Assert.Contains("<h2 class=\"dt\">January 2027, from 18 December</h2>", timeline);
        Assert.Contains("<h2 class=\"dt\">December 2026, from 20 November</h2>", timeline);
    }

    [Fact]
    public async Task With_a_day_before_16_the_deposit_page_passes_the_month_to_the_budget()
    {
        var browser = await SignedIn();
        await SetMonthStart(browser, "15");

        var deposit = await Get(browser, "/budget/inleg");
        var budget = await Get(browser, "/budget?van=joint&datum=2027-01-01&maand=2027-01-01");

        Assert.Contains("href=\"/budget?van=joint&datum=2026-12-31\"", deposit);
        Assert.Contains("href=\"/budget?van=joint&datum=2027-01-01&maand=2027-01-01\"", deposit);
        Assert.Contains("datum=2027-01-01&maand=2027-01-01", budget);
    }

    [Fact]
    public async Task A_month_that_is_not_a_month_is_named_and_the_budget_still_shows()
    {
        var browser = await SignedIn();

        var budget = await Get(browser, "/budget?maand=soon");

        Assert.Contains("That month is not right: “soon”. You see the month of the date.", WebUtility.HtmlDecode(budget));
        Assert.Contains("Power", budget);
    }

    private static async Task<string> SetMonthStart(HttpClient browser, string day)
    {
        var response = await TemporaryHost.Submit(browser, "/budget/inleg", "/budget/inleg", ("day", day));
        return response.Headers.Location!.OriginalString;
    }

    private void Balance(decimal amount) => Balances.Add(new Balance(_joint, Today, amount, User));

    private void YearlyBillPaid() => Pay(new(2026, 12, 24), -480, new Placement.OnLines([(_insurance, -480m)]));

    private void Pay(DateOnly date, decimal amount, Placement placement)
    {
        var reference = $"ref-{++_payments}";
        Transactions.Import(
            [new BankTransaction(JointNumber, reference, date, amount, "NL00TEST0000000001", "Sample shop", "Card", "Sample", null, null)],
            "knab.csv", User);
        var stored = Transactions.Payments().Single(payment => payment.Transaction.Reference == reference);
        Transactions.Place(stored.Id, placement, new PlacedBy.Person(User));
    }

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        _joint = Transactions.AddAccount(JointNumber, "Joint account", AccountKind.Joint, "joint");
        _savings = Transactions.AddAccount("1000001", "Bills savings", AccountKind.Bills, "joint");
        var budget = _host.Services.GetRequiredService<BudgetStore>();
        _power = budget.AddLine(new NewLine("joint", "Home", "Power", null, LineKind.Bill,
            new AmountVersion(610, Rhythm.Monthly, null)), User);
        _insurance = budget.AddLine(new NewLine("joint", "Home", "Home insurance", null, LineKind.Bill,
            new AmountVersion(480, Rhythm.Yearly, null)), User);
        return browser;
    }
}
