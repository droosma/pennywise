using System.Net;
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
