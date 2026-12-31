using System.Net;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class DepositPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";

    private readonly TemporaryHost _host = new();
    private readonly Clock _clock = new();

    public DepositPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    [Fact]
    public async Task A_reserve_that_fills_lowers_next_month_and_the_start_page_says_so()
    {
        var browser = await SignedIn();
        Sample(setAside: 183.33m);

        var page = await Get(browser, "/budget/inleg");
        var start = await Get(browser, "/");

        Assert.Contains("December 2026</span><span class=\"n\">January 2027</span>", page);
        Assert.Contains("<bdi>Robin</bdi></span>\n<span class=\"n\">€ 550<small>,00</small></span>\n<span class=\"n\">€ 540<small>,00</small></span>", page);
        Assert.Contains("datum=2026-12-30\">€ 916<small>,67</small></a>", page);
        Assert.Contains("datum=2027-01-01\">€ 900<small>,00</small></a>", page);
        Assert.Contains("<li>Pest control is full: € 16,67 less</li>", page);
        Assert.Contains("Full in January 2027, does not count", page);
        Assert.Contains("From 1 January 2027 the deposit changes. Pest control is full: € 16,67 less. <a href=\"/budget/inleg\">See the deposit</a>", start);
    }

    [Fact]
    public async Task Without_a_difference_the_start_page_says_nothing()
    {
        var browser = await SignedIn();
        Sample(setAside: 100);

        Assert.DoesNotContain("the deposit changes", await Get(browser, "/"));
        Assert.Contains("Nothing. It is the same as December 2026.", await Get(browser, "/budget/inleg"));
    }

    [Fact]
    public async Task The_budget_page_the_start_page_and_the_excel_file_show_the_deposit_of_the_app()
    {
        var browser = await SignedIn();
        var pests = Sample(setAside: 200, asOf: new(2026, 11, 30));

        var budget = await Get(browser, "/budget");
        var deposit = await Get(browser, "/budget/inleg");
        var start = await Get(browser, "/");

        Assert.Contains($"<summary class=\"r leaf full\">", budget);
        Assert.Contains("€ 200,00 per year · reserve · full, does not count</span><span class=\"n\">€ 0<small>,00</small></span>", budget);
        Assert.Contains("datum=2026-12-30\">€ 900<small>,00</small></a>", deposit);
        Assert.Contains("€ 540<small>,00</small>", start);

        var follower = _host.Services.GetRequiredService<ExcelFollower>();
        await follower.StopAsync(CancellationToken.None);
        using var workbook = new XLWorkbook(follower.FilePath);
        workbook.RecalculateAllFormulas();
        var sheet = workbook.Worksheet("Budget");
        Assert.Equal("Gereserveerd", sheet.Cell(3, 11).GetString());
        var reserve = sheet.RowsUsed().Single(row => row.Cell(3).GetString() == "Pest control");
        Assert.Equal((0d, 200d), (reserve.Cell(9).Value.GetNumber(), reserve.Cell(11).Value.GetNumber()));
        Assert.Equal(900d, sheet.RowsUsed().Single(row => row.Cell(1).GetString() == "Totaal Gezamenlijk").Cell(9).Value.GetNumber());
        var robin = sheet.RowsUsed().Single(row => row.Cell(1).GetString() == "Robin" && row.Cell(3).HasFormula);
        Assert.Equal(540d, robin.Cell(4).Value.GetNumber());

        reserve.Cell(6).Value = 400;
        workbook.RecalculateAllFormulas();
        Assert.Equal(400d / 12, reserve.Cell(9).Value.GetNumber(), 9);
    }

    [Fact]
    public async Task A_new_amount_set_aside_writes_the_excel_file_again()
    {
        var browser = await SignedIn();
        Sample(setAside: 100);
        var follower = _host.Services.GetRequiredService<ExcelFollower>();
        await follower.StopAsync(CancellationToken.None);

        Balances.Save(new PotSettings(250,
            new Dictionary<long, ReserveStart> { [2] = new(new(2026, 11, 30), 200) }, new Dictionary<long, int?>()),
            Balances.Revision);
        Assert.NotNull(follower.State.BehindSince);
        await follower.StopAsync(CancellationToken.None);

        using var workbook = new XLWorkbook(follower.FilePath);
        Assert.Equal(200d, workbook.Worksheet("Budget").RowsUsed()
            .Single(row => row.Cell(3).GetString() == "Pest control").Cell(11).Value.GetNumber());
    }

    [Fact]
    public async Task An_amount_typed_this_month_shows_in_the_excel_file_and_leaves_the_deposit_of_this_month()
    {
        var browser = await SignedIn();
        var pests = Sample(setAside: null);
        var before = await Get(browser, "/budget/inleg");

        Balances.Save(new PotSettings(250,
            new Dictionary<long, ReserveStart> { [pests] = new(new(2026, 12, 15), 100) }, new Dictionary<long, int?>()),
            Balances.Revision);
        var after = await Get(browser, "/budget/inleg");

        Assert.Contains("datum=2026-12-30\">€ 900<small>,00</small></a>", before);
        Assert.Contains("datum=2026-12-30\">€ 900<small>,00</small></a>", after);
        Assert.Contains("datum=2027-01-01\">€ 916<small>,67</small></a>", after);
        var reserve = await ExcelReserve();
        Assert.Equal((0d, 100d), reserve);
    }

    [Fact]
    public async Task An_amount_typed_this_month_is_in_the_excel_file_also_without_a_bills_account()
    {
        await SignedIn();
        var pests = Sample(setAside: null);

        Balances.Save(new PotSettings(250,
            new Dictionary<long, ReserveStart> { [pests] = new(new(2026, 12, 15), 200) }, new Dictionary<long, int?>()),
            Balances.Revision);
        var transactions = _host.Services.GetRequiredService<TransactionStore>();
        transactions.ChangeAccount(transactions.Accounts().Single().Id, "Savings", AccountKind.Pot, "joint");
        Assert.Null(Balances.BillsAccount);

        var (perMonth, held) = await ExcelReserve();
        Assert.Equal((16.67d, 200d), (Math.Round(perMonth, 2), held));
    }

    [Fact]
    public async Task A_payment_from_a_reserve_writes_the_excel_file_again()
    {
        await SignedIn();
        var pests = Sample(setAside: 200);
        var transactions = _host.Services.GetRequiredService<TransactionStore>();
        var id = transactions.Import(
            [new BankTransaction("NL00TEST0123456789", "ref-1", new(2026, 12, 20), -50, "NL00TEST0000000001",
                "Sample shop", "Transfer", "Sample", null, null)],
            "knab.csv", User).Added.Single().Id;
        var follower = _host.Services.GetRequiredService<ExcelFollower>();
        await follower.StopAsync(CancellationToken.None);
        Assert.Null(follower.State.BehindSince);

        transactions.Place(id, new Placement.OnLines([(pests, -50)]), new PlacedBy.Person(User));

        Assert.NotNull(follower.State.BehindSince);
        Assert.Equal(150d, (await ExcelReserve()).Held);
    }

    [Fact]
    public async Task A_difference_of_rounding_only_is_not_called_the_same()
    {
        var browser = await SignedIn();
        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        var insurance = Line("Insurance", LineKind.Bill, 100, Rhythm.Yearly);
        Budget.ChangeAmount(insurance, new AmountVersion(100.05m, Rhythm.Yearly, new(2027, 1, 1)), null, User);

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("The amounts differ by cents only, because of rounding.", page);
        Assert.DoesNotContain("It is the same as", page);
    }

    [Fact]
    public async Task A_full_reserve_that_nobody_said_anything_about_is_named()
    {
        var browser = await SignedIn();
        Sample(setAside: null);

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("Nobody said what is already set aside for Pest control, so it counts as full before the first payment.", page);
    }

    [Fact]
    public async Task A_raised_reserve_has_the_same_amounts_in_the_app_and_the_excel_file_in_each_month()
    {
        var browser = await SignedIn();
        var pests = Sample(setAside: null);
        Budget.ChangeAmount(pests, new AmountVersion(400, Rhythm.Yearly, new(2027, 1, 1)), null, User);

        foreach (var (month, held, prefill, perMonth, total) in new[]
        {
            (1, 233.33, "233,33", 33.33, "933<small>,33"),
            (2, 266.67, "266,66", 33.33, "933<small>,33"),
            (6, 400, "400,00", 33.33, "933<small>,33"),
            (7, 400, "400,00", 0, "900<small>,00"),
        })
        {
            _clock.Fixed = new DateTimeOffset(new DateOnly(2027, month, 15), new TimeOnly(12, 0), TimeSpan.Zero);
            await _host.SignIn(browser, Listed);

            var excel = await ExcelReserve();
            var settings = await Get(browser, "/instellingen");
            var page = await Get(browser, "/budget/inleg");

            Assert.Equal((perMonth, held), (Math.Round(excel.PerMonth, 2), excel.Held));
            Assert.Contains($"name=\"Reserves[{pests}]\" value=\"{prefill}\"", settings);
            Assert.Contains($"datum=2027-{month:00}-15\">€ {total}</small></a>", page);
        }
    }

    [Fact]
    public async Task A_reserve_that_is_lowered_in_the_middle_of_a_month_has_the_same_amount_in_the_app_and_the_excel_file()
    {
        var browser = await SignedIn();
        var pests = Sample(setAside: 100, asOf: new(2026, 11, 30));
        Budget.ChangeAmount(pests, new AmountVersion(400, Rhythm.Yearly, new(2026, 1, 1)), null, User);
        Budget.ChangeAmount(pests, new AmountVersion(150, Rhythm.Yearly, new(2026, 12, 15)), null, User);

        var budget = await Get(browser, "/budget");

        Assert.Contains("datum=2026-12-30\">€ 933<small>,33</small></a>", await Get(browser, "/budget/inleg"));
        Assert.Contains("€ 933<small>,33</small>", budget);
        Assert.Equal(33.33d, Math.Round((await ExcelReserve()).PerMonth, 2));
    }

    [Fact]
    public async Task A_reserve_that_is_raised_after_the_first_of_the_month_is_not_called_full()
    {
        var browser = await SignedIn();
        var pests = Sample(setAside: 200, asOf: new(2026, 11, 30));
        Budget.ChangeAmount(pests, new AmountVersion(400, Rhythm.Yearly, new(2026, 12, 15)), null, User);

        var budget = await Get(browser, "/budget");

        Assert.Contains("reserve · does not count this month", budget);
        Assert.DoesNotContain("full, does not count", budget);
    }

    [Fact]
    public async Task The_message_after_a_new_amount_has_the_total_of_the_budget_page()
    {
        var browser = await SignedIn();
        Sample(setAside: 200, asOf: new(2026, 11, 30));
        var rent = Budget.Lines().Single(line => line.Name == "Rent").Id;

        var saved = await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint",
            ("Line", $"{rent}"), ("Amount", "950"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"),
            ("Seen", $"{Budget.Changes().Max(change => change.Id)}"));
        var page = await Get(browser, saved.Headers.Location!.ToString());

        Assert.Contains("Joint: € 950<small>,00</small> per month", page);
    }

    [Fact]
    public async Task A_reserve_that_changed_in_the_middle_of_a_month_follows_a_new_amount_in_the_excel_file()
    {
        await SignedIn();
        var pests = Sample(setAside: 100, asOf: new(2026, 11, 30));
        Budget.ChangeAmount(pests, new AmountVersion(400, Rhythm.Yearly, new(2026, 12, 15)), null, User);
        var follower = _host.Services.GetRequiredService<ExcelFollower>();
        await follower.StopAsync(CancellationToken.None);

        using var workbook = new XLWorkbook(follower.FilePath);
        var row = workbook.Worksheet("Budget").RowsUsed().Single(row => row.Cell(3).GetString() == "Pest control");
        double PerMonthFor(double amount)
        {
            row.Cell(6).Value = amount;
            workbook.RecalculateAllFormulas();
            return Math.Round(row.Cell(9).Value.GetNumber(), 2);
        }

        Assert.Equal(
            (16.67d, 58.33d, 0d, 16.67d),
            (PerMonthFor(400), PerMonthFor(700), PerMonthFor(0), PerMonthFor(400)));
    }

    [Fact]
    public async Task The_messages_of_the_line_page_have_the_total_with_a_full_reserve()
    {
        var browser = await SignedIn();
        Sample(setAside: 200, asOf: new(2026, 11, 30));
        var rent = Budget.Lines().Single(line => line.Name == "Rent").Id;
        var address = $"/budget/regel/{rent}";

        string Seen() => $"{Budget.Changes().Where(change => change.LineId == rent).Max(change => change.Id)}";

        var changed = await TemporaryHost.Submit(browser, address, address,
            ("Amount", "950"), ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Group", "Home"),
            ("Name", "Rent"), ("Seen", Seen()));
        var afterChange = await Get(browser, changed.Headers.Location!.ToString());
        var corrected = await TemporaryHost.Submit(browser, address, $"{address}?handler=Correct",
            ("Kind", nameof(LineKind.Bill)), ("Owner", "Sam"),
            ("Seen", Seen()));
        var afterCorrection = await Get(browser, corrected.Headers.Location!.ToString());

        Assert.Contains("Joint: € 950<small>,00</small> per month", afterChange);
        Assert.Contains("Per month: Joint € 0,00", afterCorrection);
    }

    [Fact]
    public async Task Without_a_budget_or_without_incomes_the_page_says_what_to_do()
    {
        var browser = await SignedIn();

        Assert.Contains("Without budget lines there is nothing to deposit.", await Get(browser, "/budget/inleg"));

        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("There is no income yet, so the total is not divided.", page);
        Assert.Contains("€ 900<small>,00</small></a>", page);
    }

    private async Task<(double PerMonth, double Held)> ExcelReserve()
    {
        var follower = _host.Services.GetRequiredService<ExcelFollower>();
        await follower.StopAsync(CancellationToken.None);
        using var workbook = new XLWorkbook(follower.FilePath);
        workbook.RecalculateAllFormulas();
        var row = workbook.Worksheet("Budget").RowsUsed().Single(row => row.Cell(3).GetString() == "Pest control");
        return (row.Cell(9).Value.GetNumber(), row.Cell(11).Value.GetNumber());
    }

    private long Sample(decimal? setAside, DateOnly? asOf = null)
    {
        _host.Services.GetRequiredService<TransactionStore>()
            .AddAccount("NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");
        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        var pests = Line("Pest control", LineKind.Reserve, 200, Rhythm.Yearly);
        Budget.AddIncome(new Income("Robin", 3000, null), User);
        Budget.AddIncome(new Income("Sam", 2000, null), User);
        if (setAside is { } amount)
        {
            Balances.Save(new PotSettings(250,
                new Dictionary<long, ReserveStart> { [pests] = new(asOf ?? new(2026, 11, 15), amount) },
                new Dictionary<long, int?>()), Balances.Revision);
        }

        return pests;
    }

    private long Line(string name, LineKind kind, decimal amount, Rhythm rhythm) => Budget.AddLine(
        new NewLine("joint", "Home", name, null, kind, new AmountVersion(amount, rhythm, null)), User);

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path)).ReplaceLineEndings("\n");

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(new DateOnly(2026, 12, 30), new TimeOnly(12, 0), TimeSpan.Zero);
        return browser;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset? Fixed { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }
}
