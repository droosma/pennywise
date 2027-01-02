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
        Assert.Contains("<bdi>Pest control</bdi></a> <small>full</small></span><span class=\"n diff\">− € 16<small>,67</small></span>", page);
        Assert.Contains("Full in January 2027, does not count", page);
        Assert.Contains("<a href=\"/budget/inleg\">The deposit goes down from 1 January</a>", start);
        Assert.Contains("<span class=\"n was\">December</span><span class=\"n\">January</span><span class=\"n diff\">Less</span>", start);
        Assert.Contains("<bdi>Robin</bdi></span><span class=\"n was\">€ 550<small>,00</small></span><span class=\"n\"><strong>€ 540<small>,00</small></strong></span><span class=\"n diff\">− € 10<small>,00</small></span>", start);
        Assert.Contains("<summary>Why: 1 change</summary>", start);
    }

    [Fact]
    public async Task Without_a_difference_the_start_page_says_nothing()
    {
        var browser = await SignedIn();
        Sample(setAside: 100);

        Assert.DoesNotContain("class=\"news\"", await Get(browser, "/"));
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
        Assert.Contains("€ 200,00 per year · stop saving · full, does not count</span><span class=\"n\">€ 0<small>,00</small></span>", budget);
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
    public async Task The_news_has_a_row_for_each_person_and_reasons_that_add_up()
    {
        var browser = await SignedIn();
        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        Budget.AddIncome(new Income("Robin", 3000, null), User);
        Budget.AddIncome(new Income("Sam", 2000, null), User);
        var first = new DateOnly(2027, 1, 1);
        var robin = Personal("Robin", "Health insurance", new AmountVersion(130, Rhythm.Monthly, null));
        var sam = Personal("Sam", "Health insurance", new AmountVersion(130, Rhythm.Monthly, null));
        Budget.ChangeAmount(robin, new AmountVersion(148, Rhythm.Monthly, first), null, User);
        Budget.ChangeAmount(sam, new AmountVersion(148, Rhythm.Monthly, first), null, User);
        Personal("Robin", "Medicines", new AmountVersion(12.50m, Rhythm.Monthly, first));
        var excess = Line("Health excess", LineKind.Reserve, 480, Rhythm.Yearly);
        Budget.ChangeAmount(excess, new AmountVersion(520, Rhythm.Yearly, first), null, User);
        Balances.Save(new PotSettings(250,
            new Dictionary<long, ReserveStart> { [excess] = new(new(2026, 11, 30), 480) }, new Dictionary<long, int?>()),
            Balances.Revision);

        var start = await Get(browser, "/");
        var page = await Get(browser, "/budget/inleg");

        foreach (var shown in new[] { start, page })
        {
            Assert.Contains($"<a href=\"/budget/regel/{excess}\"><bdi>Health excess</bdi></a> <small>only in January</small></span><span class=\"n diff\">+ € 40<small>,00</small></span>", shown);
            Assert.Contains($"<bdi>Health insurance</bdi>, <a class=\"person\" href=\"/budget/regel/{robin}\"><bdi>Robin</bdi></a> and <a class=\"person\" href=\"/budget/regel/{sam}\"><bdi>Sam</bdi></a></span><span class=\"n diff\">+ € 36<small>,00</small></span>", shown);
            Assert.Contains("<bdi>Medicines, Robin</bdi></a> <small>new</small></span><span class=\"n diff\">+ € 12<small>,50</small></span>", shown);
            Assert.Contains("<span class=\"name\">Together</span><span class=\"n diff\">+ € 88<small>,50</small></span>", shown);
            Assert.DoesNotContain("Rows are rounded", shown);
        }

        Assert.Contains("The deposit goes up from 1 January</a>", start);
        Assert.Contains("<summary>Why: 3 changes</summary>", start);
        Assert.DoesNotContain("<details open", start);
        Assert.Contains("<span class=\"n\"><strong>€ 724<small>,50</small></strong></span><span class=\"n diff\">+ € 54<small>,50</small></span>", start);
        Assert.Contains("<span class=\"n\"><strong>€ 524<small>,00</small></strong></span><span class=\"n diff\">+ € 34<small>,00</small></span>", start);
    }

    [Fact]
    public async Task The_same_change_in_the_parts_of_a_line_is_one_row_that_opens_the_budget_at_the_line()
    {
        var browser = await SignedIn();
        var first = new DateOnly(2027, 1, 1);
        var kim = Part("Health insurance", "Kim", new AmountVersion(130, Rhythm.Monthly, null));
        var sam = Part("Health insurance", "Sam", new AmountVersion(130, Rhythm.Monthly, null));
        Budget.ChangeAmount(kim, new AmountVersion(148, Rhythm.Monthly, first), null, User);
        Budget.ChangeAmount(sam, new AmountVersion(148, Rhythm.Monthly, first), null, User);
        var taxes = Enumerable.Range(1, 5)
            .Select(part => Part("Local taxes", $"Tax {part}", new AmountVersion(2, Rhythm.Monthly, first)))
            .ToList();

        var start = await Get(browser, "/");
        var page = await Get(browser, "/budget/inleg");

        foreach (var shown in new[] { start, page })
        {
            Assert.Contains($"<a href=\"/budget?van=joint&open=Care#regel-{kim}\"><bdi>Health insurance</bdi></a>, <bdi>Kim</bdi> and <bdi>Sam</bdi></span><span class=\"n diff\">+ € 36<small>,00</small></span>", shown);
            Assert.Contains($"<a href=\"/budget?van=joint&open=Care&datum=2027-01-01#regel-{taxes[0]}\"><bdi>Local taxes</bdi></a>, <bdi>5 parts</bdi> <small>new</small></span><span class=\"n diff\">+ € 10<small>,00</small></span>", shown);
            Assert.Contains("<span class=\"name\">Together</span><span class=\"n diff\">+ € 46<small>,00</small></span>", shown);
        }

        Assert.Contains("<summary>Why: 2 changes</summary>", start);
        var budget = await Get(browser, "/budget?van=joint&open=Care&datum=2027-01-01");
        Assert.All(taxes.Append(kim).Append(sam), id => Assert.Contains($"id=\"regel-{id}\"", budget));
    }

    [Fact]
    public async Task Two_persons_with_two_parts_each_get_a_link_to_their_own_budget()
    {
        var browser = await SignedIn();
        var amount = new AmountVersion(5, Rhythm.Monthly, new DateOnly(2027, 1, 1));
        var sam = OwnPart("Sam", "Phone", "Home", amount);
        OwnPart("Sam", "Phone", "Work", amount);
        var kim = OwnPart("Kim", "Phone", "Home", amount);
        OwnPart("Kim", "Phone", "Work", amount);

        var start = await Get(browser, "/");
        var page = await Get(browser, "/budget/inleg");

        foreach (var shown in new[] { start, page })
        {
            Assert.Contains($"<bdi>Phone</bdi>, <a class=\"person\" href=\"/budget?van=Kim&open=Care&datum=2027-01-01#regel-{kim}\"><bdi>Kim</bdi></a> and <a class=\"person\" href=\"/budget?van=Sam&open=Care&datum=2027-01-01#regel-{sam}\"><bdi>Sam</bdi></a> <small>new</small></span><span class=\"n diff\">+ € 20<small>,00</small></span>", shown);
        }
    }

    [Fact]
    public async Task One_person_with_two_parts_gets_a_row_that_opens_their_budget_at_the_line()
    {
        var browser = await SignedIn();
        var amount = new AmountVersion(5, Rhythm.Monthly, new DateOnly(2027, 1, 1));
        var home = OwnPart("Kim", "Phone", "Home", amount);
        OwnPart("Kim", "Phone", "Work", amount);

        var start = await Get(browser, "/");
        var page = await Get(browser, "/budget/inleg");

        foreach (var shown in new[] { start, page })
        {
            Assert.Contains($"<a href=\"/budget?van=Kim&open=Care&datum=2027-01-01#regel-{home}\"><bdi>Phone</bdi></a>, <bdi>Home</bdi> and <bdi>Work</bdi>, <bdi>Kim</bdi> <small>new</small></span><span class=\"n diff\">+ € 10<small>,00</small></span>", shown);
        }
    }

    private long OwnPart(string owner, string name, string part, AmountVersion amount) =>
        Budget.AddLine(new NewLine(owner, "Care", name, part, LineKind.Bill, amount, true), User);

    private long Part(string name, string part, AmountVersion amount) =>
        Budget.AddLine(new NewLine("joint", "Care", name, part, LineKind.Bill, amount), User);

    [Fact]
    public async Task Up_for_one_person_and_down_for_the_other_is_called_a_change()
    {
        var browser = await SignedIn();
        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        Budget.AddIncome(new Income("Robin", 3000, null), User);
        Budget.AddIncome(new Income("Sam", 2000, null), User);
        Budget.AddIncome(new Income("Sam", 3000, new DateOnly(2027, 1, 1)), User);

        var start = await Get(browser, "/");

        Assert.Contains("The deposit changes from 1 January</a>", start);
        Assert.Contains("<span class=\"n diff\">Difference</span>", start);
        Assert.Contains("<a href=\"/budget/inkomen\"><bdi>Income, Sam</bdi></a></span><span class=\"n diff\"></span>", start);
        Assert.DoesNotContain("Together", start);
        Assert.DoesNotContain("do not add up", start);
    }

    [Fact]
    public async Task Without_incomes_the_news_has_the_total_in_place_of_the_persons()
    {
        var browser = await SignedIn();
        var rent = Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        Budget.ChangeAmount(rent, new AmountVersion(950, Rhythm.Monthly, new(2027, 1, 1)), null, User);

        var start = await Get(browser, "/");

        Assert.Contains("<bdi>Total</bdi></span><span class=\"n was\">€ 900<small>,00</small></span><span class=\"n\"><strong>€ 950<small>,00</small></strong></span><span class=\"n diff\">+ € 50<small>,00</small></span>", start);
    }

    [Fact]
    public async Task Reasons_that_miss_the_difference_by_a_cent_say_that_this_is_rounding()
    {
        var browser = await SignedIn();
        Line("Road tax", LineKind.Bill, 100, Rhythm.Yearly);
        Budget.AddLine(new NewLine("joint", "Home", "Water board", null, LineKind.Bill,
            new AmountVersion(100, Rhythm.Yearly, new(2027, 1, 1))), User);

        var start = await Get(browser, "/");
        var page = await Get(browser, "/budget/inleg");

        foreach (var shown in new[] { start, page })
        {
            Assert.Contains("<bdi>Water board</bdi></a> <small>new</small></span><span class=\"n diff\">+ € 8<small>,33</small></span>", shown);
            Assert.Contains("<span class=\"name\">Together</span><span class=\"n diff\">+ € 8<small>,34</small></span>", shown);
            Assert.Contains("Rows are rounded to the cent, the total is exact.", shown);
            Assert.DoesNotContain("do not add up", shown);
        }
    }

    [Fact]
    public async Task Incomes_that_start_next_month_give_no_amount_for_this_month_and_no_difference()
    {
        var browser = await SignedIn();
        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        Budget.AddIncome(new Income("Robin", 3000, new DateOnly(2027, 1, 1)), User);
        Budget.AddIncome(new Income("Sam", 2000, new DateOnly(2027, 1, 1)), User);

        var start = await Get(browser, "/");

        Assert.Contains("The deposit changes from 1 January</a>", start);
        Assert.Contains("<span class=\"n diff\">Difference</span>", start);
        Assert.Contains("<bdi>Robin</bdi></span><span class=\"n was\"></span><span class=\"n\"><strong>€ 540<small>,00</small></strong></span><span class=\"n diff\"></span>", start);
        Assert.Contains("<bdi>Sam</bdi></span><span class=\"n was\"></span><span class=\"n\"><strong>€ 360<small>,00</small></strong></span><span class=\"n diff\"></span>", start);
    }

    [Fact]
    public void A_person_with_a_share_only_this_month_keeps_a_row_with_the_drop()
    {
        var now = new DepositMonth(new(2026, 12, 1), 900,
            [new Share("Robin", 0.5m, 450), new Share("Sam", 0.5m, 450)], [], []);
        var next = new DepositMonth(new(2027, 1, 1), 900, [new Share("Robin", 1, 900)], [], []);

        var news = DepositNews.Of(new DepositOutlook(now, next, now.Month, next.Month));

        Assert.Equal([("Robin", 450m), ("Sam", -450m)], news.Rows.Select(row => (row.Name, row.Difference!.Value)));
    }

    [Theory]
    [InlineData(DepositChange.Stops, "stops")]
    [InlineData(DepositChange.WasUsed, "was used")]
    public void A_line_that_stops_or_was_used_says_so(DepositChange change, string word)
    {
        var month = new DepositMonth(new(2027, 1, 1), 0, [], [], []);
        var news = DepositNews.Of(new DepositOutlook(month, month, month.Month, month.Month));

        Assert.Equal(word, news.Word(new DepositReason([2], "Pest control", [], change, -10)));
    }

    private long Personal(string owner, string name, AmountVersion amount) =>
        Budget.AddLine(new NewLine(owner, "Care", name, null, LineKind.Bill, amount, true), User);

    [Fact]
    public async Task A_full_reserve_that_nobody_said_anything_about_is_named()
    {
        var browser = await SignedIn();
        Sample(setAside: null);

        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("<h3>What is already set aside for Pest control?</h3>", page);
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
            var row = await Get(browser, $"/budget?regel={pests}");
            var page = await Get(browser, "/budget/inleg");

            Assert.Equal((perMonth, held), (Math.Round(excel.PerMonth, 2), excel.Held));
            Assert.Contains($"name=\"SetAside\" inputmode=\"decimal\" autocomplete=\"off\" value=\"{prefill}\"", row);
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

        Assert.Contains("stop saving · does not count this month", budget);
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
        Assert.Contains("<bdi>Joint</bdi></span><span class=\"n\">€ 0,00</span>", afterCorrection);
    }

    [Fact]
    public async Task Without_a_budget_or_without_incomes_the_page_says_what_to_do()
    {
        var browser = await SignedIn();

        Assert.Contains("Without budget lines there is nothing to deposit.", await Get(browser, "/budget/inleg"));

        Line("Rent", LineKind.Bill, 900, Rhythm.Monthly);
        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("There is no income yet, so the total is not divided", page);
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
