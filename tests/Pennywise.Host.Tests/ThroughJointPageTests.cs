using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class ThroughJointPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private const string Joint = "NL00TEST0123456789";

    private readonly TemporaryHost _host = new();
    private readonly Clock _clock = new();

    public ThroughJointPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task A_new_personal_line_can_be_paid_through_the_joint_account_and_the_history_says_so()
    {
        var browser = await SignedIn();
        Sample(through: false);

        var saved = await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            ("Amount", "10"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Kind", "Bill"),
            ("Owner", "Sam"), ("Group", "Insurance"), ("Name", "Glasses"), ("ThroughJoint", "true"), ("Seen", "0"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var line = Budget.Lines().Single(line => line.Name == "Glasses");
        Assert.True(line.ThroughJoint);
        Assert.Contains("paid through the joint account", await Get(browser, $"/budget/regel/{line.Id}"));
    }

    [Fact]
    public async Task The_form_for_a_new_line_has_the_tick_and_a_second_send_with_another_tick_is_refused()
    {
        var browser = await SignedIn();
        Sample(through: false);
        (string, string)[] typed =
        [
            ("Amount", "10"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Kind", "Bill"),
            ("Owner", "Sam"), ("Group", "Insurance"), ("Name", "Glasses"), ("Seen", "0"),
        ];

        Assert.Contains("name=\"ThroughJoint\"", await Get(browser, "/budget/regel"));
        await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel", typed);
        var again = await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel", [.. typed, ("ThroughJoint", "true")]);
        var page = WebUtility.HtmlDecode(await again.Content.ReadAsStringAsync());

        Assert.Contains("Glasses is already in Insurance.", TemporaryHost.WithoutLinks(page));
        Assert.False(Assert.Single(Budget.Lines(), line => line.Name == "Glasses").ThroughJoint);
    }

    [Fact]
    public async Task A_new_joint_line_with_the_tick_is_refused_with_the_reason()
    {
        var browser = await SignedIn();

        var refused = await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            ("Amount", "10"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Kind", "Bill"),
            ("Owner", "joint"), ("Group", "Insurance"), ("Name", "Glasses"), ("ThroughJoint", "true"), ("Seen", "0"));
        var page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());

        Assert.Contains("Only a personal line can be paid through the joint account. Choose a person, or remove the tick.", page);
        Assert.Empty(Budget.Lines());
    }

    [Fact]
    public async Task The_tick_on_the_page_of_a_line_is_saved_with_its_history_and_a_move_to_joint_removes_it()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: false);
        var address = $"/budget/regel/{bicycle}";
        string Seen() => $"{Budget.Changes().Where(change => change.LineId == bicycle).Max(change => change.Id)}";

        var saved = await TemporaryHost.Submit(browser, address, address,
            ("Amount", "25"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Group", "Insurance"),
            ("Name", "Bicycle insurance"), ("ThroughJoint", "true"), ("Seen", Seen()));
        var marked = await Get(browser, saved.Headers.Location!.ToString());

        Assert.Contains("Now paid through the joint account", marked);
        Assert.Contains("Paid through the joint account: no → yes", marked);
        Assert.Contains("name=\"ThroughJoint\" value=\"true\" checked", marked);

        await TemporaryHost.Submit(browser, address, $"{address}?handler=Correct",
            ("Kind", nameof(LineKind.Bill)), ("Owner", "joint"), ("Seen", Seen()));
        var moved = await Get(browser, address);

        Assert.False(Budget.Lines().Single(line => line.Id == bicycle).ThroughJoint);
        Assert.Contains("Paid through the joint account: yes → no", moved);
        Assert.DoesNotContain("name=\"ThroughJoint\"", moved);
    }

    [Fact]
    public async Task A_save_without_the_tick_removes_it_and_says_so()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: true);
        var address = $"/budget/regel/{bicycle}";

        var saved = await TemporaryHost.Submit(browser, address, address,
            ("Amount", "25"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Group", "Insurance"),
            ("Name", "Bicycle insurance"), ("Seen", Seen(bicycle)));
        var page = await Get(browser, saved.Headers.Location!.ToString());

        Assert.False(Budget.Lines().Single(line => line.Id == bicycle).ThroughJoint);
        Assert.Contains("No longer paid through the joint account", page);
        Assert.Contains("Paid through the joint account: yes → no", page);
    }

    [Theory]
    [InlineData("25", "E-bike insurance", "Saved: Bicycle insurance is now called E-bike insurance")]
    [InlineData("27", "Bicycle insurance", "From 1 January 2027. Now paid through the joint account")]
    public async Task One_save_with_the_tick_and_another_change_confirms_both(string amount, string name, string confirmed)
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: false);
        var address = $"/budget/regel/{bicycle}";

        var saved = await TemporaryHost.Submit(browser, address, address,
            ("Amount", amount), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Group", "Insurance"),
            ("Name", name), ("ThroughJoint", "true"), ("Seen", Seen(bicycle)));
        var page = await Get(browser, saved.Headers.Location!.ToString());

        Assert.True(Budget.Lines().Single(line => line.Id == bicycle).ThroughJoint);
        Assert.Contains(confirmed, page);
        Assert.Contains("Now paid through the joint account", page);
    }

    [Theory]
    [InlineData(false, "You ticked “Paid through the joint account”.")]
    [InlineData(true, "You removed the tick “Paid through the joint account”.")]
    public async Task A_changed_tick_on_a_page_that_is_behind_is_named_and_not_saved(bool stored, string typed)
    {
        var browser = await SignedIn();
        var bicycle = Sample(stored);
        var address = $"/budget/regel/{bicycle}";
        (string, string)[] tick = stored ? [] : [("ThroughJoint", "true")];

        var refused = await TemporaryHost.Submit(browser, address, address,
            [("Amount", "25"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Group", "Insurance"),
                ("Name", "Bicycle insurance"), ("Seen", "0"), .. tick]);
        var page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());

        Assert.Contains("Nothing is saved.", page);
        Assert.Contains(typed, page);
        Assert.Equal(stored, Budget.Lines().Single(line => line.Id == bicycle).ThroughJoint);
    }

    [Fact]
    public async Task The_deposit_page_shows_the_share_and_the_own_costs()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: true);

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("<bdi>Sam</bdi></span>\n<span class=\"n\">€ 1.525<small>,00</small></span>", page);
        Assert.Contains("<span class=\"name leaf\">Share</span>\n<span class=\"n\">€ 1.500<small>,00</small></span>", page);
        Assert.Contains($"Your own costs in joint bills: <a href=\"/budget/regel/{bicycle}\">Bicycle insurance</a></span>\n<span class=\"n\">€ 25<small>,00</small></span>", page);
        Assert.Contains("<bdi>Kim</bdi></span>\n<span class=\"n\">€ 1.500<small>,00</small></span>", page);
        Assert.Contains("datum=2026-12-31\">€ 3.000<small>,00</small></a>", page);
        Assert.Contains("Total to deposit</span>\n<span class=\"n\">€ 3.025<small>,00</small></span>", page);
        Assert.DoesNotContain("is missing", page);
    }

    [Fact]
    public async Task A_month_with_only_the_share_names_the_line_that_is_missing()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: true);
        var id = Import(1500m, "Sam", "NL00TEST0000000001");
        Transactions.Place(id, new Placement.Deposit("Sam", new(2026, 12, 1)), new PlacedBy.Person(User));

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("<h3>€ 25,00 is missing for Sam in December 2026</h3>", page);
        Assert.Contains($"<a href=\"/budget/regel/{bicycle}\"><bdi>Bicycle insurance</bdi></a>", page);
    }

    [Fact]
    public async Task A_deposit_that_is_too_low_comes_before_the_questions()
    {
        var browser = await SignedIn();
        Sample(through: true);
        Transactions.AddAccount("NL00TEST0000000077", "Bills account", AccountKind.Bills, "joint");
        Budget.AddLine(new NewLine(BudgetView.Joint, "Home", "Pest control", null, LineKind.Reserve,
            new AmountVersion(120m, Rhythm.Yearly, null)), User);
        Transactions.Place(Import(1500m, "Sam", "NL00TEST0000000001"), new Placement.Deposit("Sam", new(2026, 12, 1)),
            new PlacedBy.Person(User));

        var page = await Get(browser, "/budget/inleg");

        var low = page.IndexOf("is missing for Sam in December 2026</h3>", StringComparison.Ordinal);
        var question = page.IndexOf("What is already set aside for Pest control?", StringComparison.Ordinal);
        Assert.InRange(low, 0, question);
    }

    [Fact]
    public async Task Two_deposits_that_are_too_low_are_counted_and_listed_by_person()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: true);
        var glasses = Budget.AddLine(new NewLine("Kim", "Care", "Glasses", null, LineKind.Bill,
            new AmountVersion(40m, Rhythm.Monthly, null), true), User);
        foreach (var (person, number, amount) in new[] { ("Sam", "NL00TEST0000000001", 1500m), ("Kim", "NL00TEST0000000002", 1501m) })
            Transactions.Place(Import(amount, person, number), new Placement.Deposit(person, new(2026, 12, 1)),
                new PlacedBy.Person(User));

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("<h3>2 times a deposit is too low</h3>", page);
        Assert.Contains("<summary>For which lines</summary>", page);
        Assert.Contains("<bdi>Kim, December 2026</bdi></span><span class=\"n\">€ 39,00</span>", page);
        Assert.Contains("<bdi>Sam, December 2026</bdi></span><span class=\"n\">€ 25,00</span>", page);
        Assert.Contains($"<a href=\"/budget/regel/{glasses}\"><bdi>Glasses</bdi></a>", page);
        Assert.Contains($"<a href=\"/budget/regel/{bicycle}\"><bdi>Bicycle insurance</bdi></a>", page);
    }

    [Fact]
    public async Task Without_incomes_the_page_still_says_that_the_total_is_not_divided()
    {
        var browser = await SignedIn();
        Transactions.AddAccount(Joint, "Joint account", AccountKind.Joint, "joint");
        Line("joint", "Home insurance", 3000m);
        Budget.AddLine(new NewLine("Sam", "Insurance", "Bicycle insurance", null, LineKind.Bill,
            new AmountVersion(25m, Rhythm.Monthly, null), true), User);

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("There is no income yet, so the total is not divided", page);
        Assert.Contains("href=\"/budget/inkomen\">Enter the incomes</a>", page);
    }

    [Fact]
    public async Task A_new_amount_of_only_a_marked_line_makes_the_start_page_say_that_the_deposit_changes()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: true);
        var address = $"/budget/regel/{bicycle}";
        await TemporaryHost.Submit(browser, address, address,
            ("Amount", "27"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Group", "Insurance"),
            ("Name", "Bicycle insurance"), ("ThroughJoint", "true"),
            ("Seen", $"{Budget.Changes().Where(change => change.LineId == bicycle).Max(change => change.Id)}"));
        var outlook = _host.Services.GetRequiredService<ReserveReader>().Read()
            .Outlook(Budget.Lines(), Budget.Incomes(), new(2026, 12, 31));

        var page = await Get(browser, "/");

        Assert.Equal(outlook.Now.Total, outlook.Next.Total);
        Assert.Equal(outlook.Now.Shares, outlook.Next.Shares);
        Assert.True(outlook.Differs);
        Assert.Contains("The deposit goes up from 1 January</a>", page);
        Assert.Contains($"<a href=\"{address}\"><bdi>Bicycle insurance, Sam</bdi></a></span><span class=\"n diff\">+ € 2<small>,00</small></span>", page);
    }

    [Theory]
    [InlineData(AccountKind.Bills)]
    [InlineData(AccountKind.Joint)]
    public async Task A_question_of_an_account_that_pays_the_bill_has_the_heading(AccountKind kind)
    {
        var browser = await SignedIn();
        Sample(through: true);
        const string other = "NL00TEST0000000005";
        Transactions.AddAccount(other, "Other account", kind, "joint");
        Transactions.Import(
            [new BankTransaction(other, "other", new(2026, 12, 20), -25m, "NL00TEST0000000009", "Sample insurer", "Transfer", "Sample", null, null)],
            "knab.csv", User);

        var page = await Get(browser, "/transacties/vragen");

        Assert.Contains("<h3>Personal, paid through joint</h3>", page);
    }

    [Fact]
    public async Task A_question_of_the_joint_account_lists_the_line_under_its_own_heading()
    {
        var browser = await SignedIn();
        Sample(through: true);
        Import(-102m, "Sample insurer", "NL00TEST0000000009");

        var page = await Get(browser, "/transacties/vragen");

        Assert.Contains("<h3>Personal, paid through joint</h3>", page);
    }

    [Fact]
    public async Task A_bill_that_costs_more_than_its_lines_says_so()
    {
        var browser = await SignedIn();
        var bicycle = Sample(through: true);
        var id = Import(-3027m, "Sample insurer", "NL00TEST0000000009");
        var lines = Budget.Lines();
        Transactions.Place(id, new Placement.OnLines(Split.ByBudget(-3027m, lines, new(2026, 12, 20))),
            new PlacedBy.Person(User));

        var list = await Get(browser, "/transacties");
        var place = await Get(browser, $"/transacties/anders/{id}");

        Assert.Contains("This bill is € 2,00 more than its lines.", list);
        Assert.Contains("This bill is € 2,00 more than its lines.", place);
    }

    [Fact]
    public async Task A_full_reserve_with_the_mark_counts_in_a_scenario_as_it_did_without_it()
    {
        var browser = await SignedIn();
        Sample(through: true);
        var glasses = Budget.AddLine(new NewLine("Sam", "Care", "Glasses", null, LineKind.Reserve,
            new AmountVersion(120m, Rhythm.Yearly, null), true), User);
        var balances = _host.Services.GetRequiredService<BalanceStore>();
        balances.Save(new PotSettings(0, new Dictionary<long, ReserveStart> { [glasses] = new(new(2026, 11, 30), 120) },
            new Dictionary<long, int?>()), balances.Revision);
        var scenario = _host.Services.GetRequiredService<ScenarioStore>().Add("Less", new(2027, 1, 1), User);

        var page = await Get(browser, $"/scenarios/{scenario}/uitkomst");

        Assert.Contains($"<a href=\"/budget/regel/{glasses}\">Glasses</a></span><span class=\"n\">€ 10<small>,00</small></span>", page);
    }

    private string Seen(long line) =>
        $"{Budget.Changes().Where(change => change.LineId == line).Max(change => change.Id)}";

    private long Sample(bool through)
    {
        Transactions.AddAccount(Joint, "Joint account", AccountKind.Joint, "joint");
        Line("joint", "Home insurance", 3000m);
        var bicycle = Budget.AddLine(new NewLine("Sam", "Insurance", "Bicycle insurance", null, LineKind.Bill,
            new AmountVersion(25m, Rhythm.Monthly, null), through), User);
        Budget.AddIncome(new Income("Kim", 3000, null), User);
        Budget.AddIncome(new Income("Sam", 3000, null), User);
        return bicycle;
    }

    private void Line(string owner, string name, decimal amount) => Budget.AddLine(
        new NewLine(owner, "Insurance", name, null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, null)), User);

    private long Import(decimal amount, string name, string from) => Transactions.Import(
        [new BankTransaction(Joint, $"ref{amount}", new(2026, 12, 20), amount, from, name, "Transfer", "Sample", null, null)],
        "knab.csv", User).Added.Single().Id;

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path)).ReplaceLineEndings("\n");

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(new DateOnly(2026, 12, 31), new TimeOnly(12, 0), TimeSpan.Zero);
        return browser;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset? Fixed { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }
}
