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
        Sample(setAside: 183.34m);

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

        Assert.Contains($"<a href=\"/budget/regel/{pests}\" class=\"r leaf full\">", budget);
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

        Balances.Save(new PotSettings(250, Balances.BillsAccount,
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

        Balances.Save(new PotSettings(250, Balances.BillsAccount,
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

        Balances.Save(new PotSettings(250, null,
            new Dictionary<long, ReserveStart> { [pests] = new(new(2026, 12, 15), 200) }, new Dictionary<long, int?>()),
            Balances.Revision);
        _host.Services.GetRequiredService<TransactionStore>()
            .AddAccount("NL00TEST0123456780", "Other bills account", AccountKind.Bills, "joint");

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
    public async Task A_new_reserve_with_a_start_date_starts_at_nothing_on_every_page()
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<TransactionStore>()
            .AddAccount("NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");
        var pests = Budget.AddLine(new NewLine("joint", "Home", "Pest control", null, LineKind.Reserve,
            new AmountVersion(200, Rhythm.Yearly, new(2027, 1, 1))), User);

        var settings = await Get(browser, "/instellingen");
        var start = await Get(browser, "/");
        _clock.Fixed = new DateTimeOffset(new DateOnly(2027, 2, 1), new TimeOnly(12, 0), TimeSpan.Zero);
        var deposit = await Get(browser, "/budget/inleg");
        var later = await Get(browser, "/instellingen");

        Assert.Contains($"name=\"Reserves[{pests}]\" value=\"0,00\"", settings);
        Assert.Contains("Nobody said what is already set aside for Pest control, so it starts at nothing on the start date.", start);
        Assert.DoesNotContain("as full before the first payment", start);
        Assert.Contains("datum=2027-02-01\">€ 16<small>,67</small></a>", deposit);
        Assert.DoesNotContain("does not count", deposit);
        Assert.Contains($"name=\"Reserves[{pests}]\" value=\"33,33\"", later);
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
        var account = _host.Services.GetRequiredService<TransactionStore>()
            .AddAccount("NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");
        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        var pests = Line("Pest control", LineKind.Reserve, 200, Rhythm.Yearly);
        Budget.AddIncome(new Income("Robin", 3000, null), User);
        Budget.AddIncome(new Income("Sam", 2000, null), User);
        if (setAside is { } amount)
        {
            Balances.Save(new PotSettings(250, account,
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
