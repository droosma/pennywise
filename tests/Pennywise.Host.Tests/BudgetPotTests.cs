using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BudgetPotTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Accounts = "/transacties/rekeningen";

    private static readonly DateOnly Today = new(2026, 12, 15);

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();

    public BudgetPotTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    [Fact]
    public async Task Each_row_says_how_often_and_when_and_only_an_unpaid_bill_asks_for_its_month()
    {
        var browser = await SignedIn();
        var unpaid = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        var paid = Add("Tax", LineKind.Bill, 300m, Rhythm.Yearly);
        var quarter = Add("Road tax", LineKind.Bill, 74m, Rhythm.EveryMonths(3));
        Add("Water", LineKind.Bill, 20m, Rhythm.Monthly);
        var repairs = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        Balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart> { [repairs] = new(Today.AddMonths(-2), 0m) },
            new Dictionary<long, int?>()), 0);
        Pay(paid, new(2026, 4, 3));
        Pay(quarter, new(2026, 11, 3));

        var page = await Page(browser, "/budget");

        Assert.Contains("<span class=\"how\">every year in April</span>", page);
        Assert.Contains("<span class=\"how\">every 3 months, next in February</span>", page);
        Assert.Contains("<span class=\"how\">every month</span>", page);
        Assert.Contains("<span class=\"how\">every year, for emergencies</span>", page);
        Assert.Contains($"aria-label=\"In which month does Insurance come?\"", page);
        Assert.Contains($"<form id=\"month-{unpaid}\" method=\"post\"", page);
        Assert.DoesNotContain($"<form id=\"month-{paid}\"", page);
        Assert.Contains("Without a month <b>1</b>", page);
    }

    [Fact]
    public async Task A_month_that_is_chosen_in_the_row_is_saved_at_once_and_Undo_takes_it_away()
    {
        var browser = await SignedIn();
        var birthday = Add("Birthday of Bo", LineKind.Bill, 75m, Rhythm.Yearly);

        var saved = await Choose(browser, birthday, "4");
        var shown = await Page(browser, saved);

        Assert.Equal(4, Balances.DueMonths()[birthday]);
        Assert.Contains("Saved: Birthday of Bo", shown);
        Assert.Contains("Every year in April", shown);
        Assert.Contains("<span class=\"how\">every year in April</span>", shown);
        Assert.DoesNotContain("Without a month", shown);

        var undone = await Page(browser, await Undo(browser, shown));

        Assert.Empty(Balances.DueMonths());
        Assert.Contains("Undone: Birthday of Bo", undone);
        Assert.Contains("Without a month <b>1</b>", undone);
    }

    [Fact]
    public async Task The_chip_shows_only_the_lines_without_a_month()
    {
        var browser = await SignedIn();
        var birthday = Add("Birthday of Bo", LineKind.Bill, 75m, Rhythm.Yearly);
        Add("Water", LineKind.Bill, 20m, Rhythm.Monthly);

        var page = await Page(browser, "/budget?without=month");

        Assert.Contains($"id=\"regel-{birthday}\"", page);
        Assert.DoesNotContain("<span class=\"name\">Water</span>", page);
        Assert.DoesNotContain("<span class=\"name\">Total</span>", page);
        Assert.Contains("class=\"chip on\" href=\"/budget?van=joint\"", page);
    }

    [Fact]
    public async Task A_form_that_is_behind_on_the_filtered_page_shows_its_row_and_says_that_nothing_is_saved()
    {
        var browser = await SignedIn();
        var birthday = Add("Birthday of Bo", LineKind.Bill, 75m, Rhythm.Yearly);
        Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        await Choose(browser, birthday, "4");

        var page = await Read(await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint&without=month&handler=Pot",
            ("Line", $"{birthday}"), ("PotSeen", "0"), ("Month", "5")));

        Assert.Contains($"id=\"regel-{birthday}\"", page);
        Assert.Contains("was changed while you were busy. Nothing is saved.", page);
        Assert.Equal(4, Balances.DueMonths()[birthday]);
    }

    [Fact]
    public async Task A_new_line_says_that_its_month_is_not_saved_when_the_months_changed_meanwhile()
    {
        var browser = await SignedIn();
        Budget.Written += () => Balances.Save(
            new PotSettings(300m, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?>()), Balances.Revision);

        var added = await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            ("Seen", "0"), ("Name", "Birthday of Bo"), ("Group", "Gifts"), ("Owner", "joint"), ("Kind", "Bill"), ("Amount", "75"),
            ("Every", "1"), ("Unit", "years"), ("From", "2027-01-01"), ("Month", "4"));
        var shown = await Page(browser, added.Headers.Location!.ToString());

        Assert.Contains("The month is not saved", shown);
        Assert.Single(Budget.Lines());
        Assert.Empty(Balances.DueMonths());
    }

    [Fact]
    public async Task A_reserve_is_changed_in_its_row_and_Undo_brings_the_old_amount_back()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 420m, Rhythm.Yearly);
        AddBalance();

        var row = await Page(browser, $"/budget?regel={reserve}");
        Assert.Contains("value=\"420,00\"", Field(row, "SetAside"));
        Assert.Contains("of € 420,00", row);

        var saved = await SaveRow(browser, reserve, ("SetAside", "150"));
        var shown = await Page(browser, saved);

        Assert.Equal(new ReserveStart(Today, 150m), Balances.ReserveStarts()[reserve]);
        Assert.Contains("€ 150,00 set aside now", shown);
        Assert.Contains("€ 150", await Page(browser, "/"));

        await Undo(browser, shown);

        Assert.Empty(Balances.ReserveStarts());
    }

    [Fact]
    public async Task A_new_amount_and_the_set_aside_amount_are_saved_with_one_button_and_undone_together()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 420m, Rhythm.Yearly);

        var shown = await Page(browser, await SaveRow(browser, reserve, ("Amount", "480"), ("SetAside", "100")));

        Assert.Equal(100m, Balances.ReserveStarts()[reserve].Amount);
        Assert.Equal(480m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);

        var undone = await Page(browser, (await PostUndo(browser, shown)).Headers.Location!.ToString());

        Assert.Contains("The next Undo brings back only the amount", undone);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Equal(420m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);
    }

    [Fact]
    public async Task Only_a_running_reserve_that_the_joint_account_pays_asks_what_is_set_aside()
    {
        var browser = await SignedIn();
        var running = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        var marked = AddOwnReserve("Glasses", through: true);
        var unmarked = AddOwnReserve("Bicycle", through: false);

        Assert.Contains("name=\"SetAside\"", Block(await Page(browser, "/budget"), running));
        var sam = await Page(browser, "/budget?van=Sam");
        Assert.Contains("name=\"SetAside\"", Block(sam, marked));
        Assert.DoesNotContain("name=\"SetAside\"", Block(sam, unmarked));

        Budget.StopLine(running, Today, User);

        Assert.DoesNotContain($"id=\"regel-{running}\"", await Page(browser, "/budget"));
    }

    [Theory]
    [InlineData("SetAside", "200,01", "This is more than a full year. Enter at most € 200,00.")]
    [InlineData("SetAside", "-5", "An amount cannot be below zero.")]
    [InlineData("SetAside", "", "Enter an amount.")]
    [InlineData("SetAside", "much", "This is not an amount.")]
    public async Task A_wrong_set_aside_amount_is_refused_at_its_field_and_nothing_is_saved(string field, string value, string message)
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);

        var page = await Read(await PostRow(browser, reserve, (field, value)));

        Assert.Contains("aria-invalid=\"true\"", Field(page, field));
        Assert.Contains($"<span class=\"error\">{message}", page);
        Assert.Equal(0, Balances.Revision);
        Assert.Empty(Balances.ReserveStarts());
    }

    [Theory]
    [InlineData("13", "Choose a month from the list.")]
    [InlineData("May", "Choose a month from the list.")]
    public async Task A_month_that_is_not_in_the_list_is_refused_and_nothing_is_saved(string value, string message)
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);

        var page = await Read(await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint&handler=Pot",
            ("Line", $"{bill}"), ("PotSeen", "0"), ("Month", value)));

        Assert.Contains(message, page);
        Assert.Empty(Balances.DueMonths());
    }

    [Theory]
    [InlineData("-1", "A buffer cannot be below zero.")]
    [InlineData("much", "This is not an amount.")]
    [InlineData("", "Enter an amount.")]
    public async Task A_wrong_buffer_is_refused_at_its_field_and_nothing_is_saved(string value, string message)
    {
        var browser = await SignedIn();
        AddBalance();

        var page = await Read(await SaveBuffer(browser, "0", value));

        Assert.Contains($"<p class=\"error\">{message}", page);
        Assert.Contains("aria-invalid=\"true\"", Field(page, "buffer"));
        Assert.Equal(0, Balances.Revision);
    }

    [Fact]
    public async Task The_buffer_is_typed_at_the_account_for_bills()
    {
        var browser = await SignedIn();
        AddBalance();
        Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        Assert.Contains("value=\"250,00\"", Field(await Page(browser, Accounts), "buffer"));

        var shown = await Page(browser, (await SaveBuffer(browser, "0", "300")).Headers.Location!.ToString());

        Assert.Contains("Saved: € 300,00 always stays on Bills.", shown);
        Assert.Equal(300m, Balances.Buffer);
        Assert.Contains("<a href=\"/transacties/rekeningen?stays=true#stays\">Buffer</a>", await Page(browser, "/"));
    }

    [Fact]
    public async Task A_form_that_is_behind_saves_nothing_and_shows_what_is_stored()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        AddBalance();
        await SaveBuffer(browser, "0", "300");

        var buffer = await Read(await SaveBuffer(browser, "0", "10"));
        var month = await Read(await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint&handler=Pot",
            ("Line", $"{bill}"), ("PotSeen", "0"), ("Month", "3")));

        Assert.Contains("The amount was changed while you were busy, so nothing is saved.", buffer);
        Assert.Contains("value=\"300,00\"", Field(buffer, "buffer"));
        Assert.Contains("was changed while you were busy. Nothing is saved.", month);
        Assert.Equal(300m, Balances.Buffer);
        Assert.Empty(Balances.DueMonths());
    }

    [Fact]
    public async Task A_set_aside_amount_that_did_not_change_keeps_its_date_also_after_a_lower_year()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        var start = new ReserveStart(new DateOnly(2026, 1, 1), 200m);
        Balances.Save(new PotSettings(250m, new Dictionary<long, ReserveStart> { [reserve] = start },
            new Dictionary<long, int?>()), 0);
        Budget.ChangeAmount(reserve, new AmountVersion(100m, Rhythm.Yearly, new DateOnly(2026, 2, 1)), null, User);

        var saved = await PostRow(browser, reserve);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(start, Balances.ReserveStarts()[reserve]);
    }

    [Fact]
    public async Task Saving_only_the_buffer_keeps_what_was_paid_from_a_reserve()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        var used = $"Used on {Dutch.Date(Today)}: € 75,00";
        Pay(reserve, Today, -75m);
        Balances.Add(new Balance(Transactions.Accounts().Single().Id, Today, 1000m, User));
        Assert.Contains(used, await Page(browser, "/"));

        await SaveBuffer(browser, "0", "300");

        Assert.Equal(300m, Balances.Buffer);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Contains(used, await Page(browser, "/"));
    }

    [Fact]
    public async Task Saving_only_the_month_of_a_bill_keeps_the_doubt_about_a_reserve()
    {
        var browser = await SignedIn();
        Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        AddBalance();

        await Choose(browser, bill, "3");

        Assert.Equal(3, Balances.DueMonths()[bill]);
        Assert.Empty(Balances.ReserveStarts());
        Assert.Contains("What is already set aside for Repairs?", await Page(browser, "/"));
    }

    [Fact]
    public async Task A_tick_confirms_the_shown_amount_and_takes_the_doubt_away()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        AddBalance();
        const string tick = "<input type=\"checkbox\" name=\"Confirmed\" value=\"true\"";
        Assert.Contains(tick, await Page(browser, $"/budget?regel={reserve}"));

        var saved = await SaveRow(browser, reserve, ("Confirmed", "true"));

        Assert.DoesNotContain(tick, await Page(browser, $"/budget?regel={reserve}"));
        Assert.Equal(new ReserveStart(Today, 200m), Balances.ReserveStarts()[reserve]);
        Assert.Contains("set aside now", await Page(browser, saved));
        Assert.DoesNotContain("What is already set aside", await Page(browser, "/"));
    }

    [Fact]
    public async Task A_save_without_a_change_writes_nothing()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);

        var shown = await Page(browser, await SaveRow(browser, reserve));

        Assert.Contains("Nothing changed.", shown);
        Assert.Equal(0, Balances.Revision);
        Assert.Empty(Balances.ReserveStarts());
    }

    [Fact]
    public async Task A_form_that_expired_says_to_try_again()
    {
        var browser = await SignedIn();
        Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);

        var response = await browser.PostAsync("/budget?handler=Pot", new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("The page had expired", await Page(browser, response.Headers.Location!.ToString()));
    }

    [Fact]
    public async Task A_birthday_in_April_holds_ten_twelfths_in_January()
    {
        var browser = await SignedIn();
        var birthday = Add("Birthday of Bo", LineKind.Bill, 75m, Rhythm.Yearly);
        await Choose(browser, birthday, "4");

        var held = Float.For(Budget.Lines().Single(), null, Balances.DueMonths()[birthday], new DateOnly(2027, 1, 15));

        Assert.Equal(62.50m, held.MustStay);
    }

    [Fact]
    public async Task A_typed_month_goes_before_the_month_of_the_last_payment_and_the_row_offers_the_month_of_two_years()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        AddBalance();
        Pay(bill, new(2025, 3, 10), reference: "T1");
        Pay(bill, new(2026, 3, 10), reference: "T2");
        Balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?> { [bill] = 5 }), 0);

        var budget = await Page(browser, "/budget");

        Assert.Contains("every year in May", budget);
        Assert.Contains("Paid in March two years in a row.", budget);
        Assert.Contains("in May 2027", await Page(browser, "/"));

        var used = await Page(browser, (await TemporaryHost.Submit(browser, "/budget", $"/budget?van=joint&handler=Pot",
            ("Line", $"{bill}"), ("PotSeen", "1"), ("OpenedMonth", "5"), ("Month", "3"))).Headers.Location!.ToString());

        Assert.Equal(3, Balances.DueMonths()[bill]);
        Assert.DoesNotContain("two years in a row", used);
    }

    [Fact]
    public async Task A_new_yearly_bill_takes_its_month_and_a_monthly_one_refuses_it()
    {
        var browser = await SignedIn();
        (string, string)[] Line(string name, string unit) =>
        [
            ("Seen", "0"), ("Name", name), ("Group", "Gifts"), ("Owner", "joint"), ("Kind", "Bill"), ("Amount", "75"),
            ("Every", "1"), ("Unit", unit), ("From", "2027-01-01"), ("Month", "4"),
        ];

        var refused = await Read(await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel", Line("Water", "months")));
        var added = await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel", Line("Birthday of Bo", "years"));

        var wrong = await Read(await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            [.. Line("Water", "months").Select(field => field.Item1 == "Every" ? ("Every", "x") : field)]));

        Assert.DoesNotContain(PotFields.MonthRefused, wrong);
        Assert.Contains(PotFields.MonthRefused, refused);
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(4, Balances.DueMonths()[Budget.Lines().Single().Id]);
    }

    [Fact]
    public async Task Update_all_amounts_saves_a_month_and_Undo_takes_it_away()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        const string update = "/budget/bijwerken";
        var page = await Page(browser, update);
        Assert.Contains($"name=\"m{bill}\"", page);

        var saved = await TemporaryHost.Submit(browser, update, $"{update}?handler=Save",
            ("Seen", Value(page, "Seen")), ("PotSeen", "0"), ("Shown", "2027-01-01"), ("From", "2027-01-01"), ("Tab", "joint"),
            ($"a{bill}", "600,00"), ($"w{bill}", "60000;12;0"), ($"o{bill}", ""), ($"m{bill}", "6"));
        var shown = await Page(browser, saved.Headers.Location!.ToString());

        Assert.Equal(6, Balances.DueMonths()[bill]);
        Assert.Contains("Saved: 1 month", shown);

        await Undo(browser, shown);

        Assert.Empty(Balances.DueMonths());
    }

    [Fact]
    public async Task An_old_Undo_does_not_take_away_a_month_that_was_chosen_later()
    {
        var browser = await SignedIn();
        var birthday = Add("Birthday of Bo", LineKind.Bill, 75m, Rhythm.Yearly);
        var first = await Page(browser, await Choose(browser, birthday, "4"));
        await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint&handler=Pot",
            ("Line", $"{birthday}"), ("PotSeen", "1"), ("OpenedMonth", "4"), ("Month", "5"));

        var refused = await Read(await PostUndo(browser, first));

        Assert.Contains("Nothing is undone", refused);
        Assert.Equal(5, Balances.DueMonths()[birthday]);
    }

    [Fact]
    public async Task An_old_Undo_does_not_take_away_a_set_aside_amount_that_was_typed_later()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 420m, Rhythm.Yearly);
        var first = await Page(browser, await SaveRow(browser, reserve, ("SetAside", "150")));
        await SaveRow(browser, reserve, ("SetAside", "200"));

        var refused = await Read(await PostUndo(browser, first));

        Assert.Contains("Nothing is undone", refused);
        Assert.Equal(200m, Balances.ReserveStarts()[reserve].Amount);
    }

    [Fact]
    public async Task Update_all_amounts_saves_an_amount_and_a_month_and_one_Undo_takes_both_back()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);

        var shown = await Page(browser, (await UpdateBoth(browser, bill)).Headers.Location!.ToString());

        Assert.Contains("Saved: 1 amount", shown);
        Assert.Contains("1 month saved too.", shown);
        Assert.Equal(6, Balances.DueMonths()[bill]);
        Assert.Equal(660m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);

        var undone = await Page(browser, (await PostUndo(browser, shown)).Headers.Location!.ToString());

        Assert.Contains("The next Undo brings back only the amounts, not the months.", undone);
        Assert.Empty(Balances.DueMonths());
        Assert.Equal(600m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);
    }

    [Fact]
    public async Task Update_all_amounts_says_that_only_the_amounts_are_saved_when_the_months_changed_meanwhile()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        Budget.Written += () => Balances.Save(
            new PotSettings(300m, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?>()), Balances.Revision);

        var shown = await Page(browser, (await UpdateBoth(browser, bill)).Headers.Location!.ToString());

        Assert.Contains("The amounts are saved. The months are not", shown);
        Assert.Contains("handler=Undo", shown);
        Assert.Empty(Balances.DueMonths());
        Assert.Equal(660m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);
    }

    [Fact]
    public async Task A_wrong_buffer_on_a_form_that_is_behind_shows_what_is_stored()
    {
        var browser = await SignedIn();
        AddBalance();
        await SaveBuffer(browser, "0", "300");

        var page = await Read(await SaveBuffer(browser, "0", "much"));

        Assert.Contains("The amount was changed while you were busy, so nothing is saved.", page);
        Assert.Contains("value=\"300,00\"", Field(page, "buffer"));
    }

    [Fact]
    public async Task A_wrong_Every_does_not_refuse_the_month_too()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);

        var page = await Read(await PostRow(browser, bill, ("Every", "x"), ("Month", "4")));

        Assert.Contains("Enter a whole number", page);
        Assert.DoesNotContain(PotFields.MonthRefused, page);
    }

    [Theory]
    [InlineData("2026-12-15", HttpStatusCode.Redirect)]
    [InlineData("2027-01-01", HttpStatusCode.OK)]
    public async Task The_limit_of_what_is_set_aside_is_the_year_that_counts_today(string from, HttpStatusCode status)
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 420m, Rhythm.Yearly);

        var response = await PostRow(browser, reserve, ("Amount", "480"), ("From", from), ("SetAside", "480"));

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(status == HttpStatusCode.Redirect, Balances.ReserveStarts().ContainsKey(reserve));
    }

    [Fact]
    public async Task A_refused_month_gets_the_focus()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);

        var page = await Read(await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint&handler=Pot",
            ("Line", $"{bill}"), ("PotSeen", "0"), ("Month", "13")));

        Assert.Contains("autofocus", Regex.Match(page, "<select name=\"Month\"[^>]*>").Value);
    }

    [Fact]
    public async Task The_old_address_sends_to_the_budget_and_the_menu_has_no_settings()
    {
        var browser = await SignedIn();

        var old = await browser.GetAsync("/instellingen");
        var page = await Page(browser, "/budget");

        Assert.Equal("/budget", old.Headers.Location!.ToString());
        Assert.DoesNotContain(">Settings</a>", page);
        Assert.DoesNotContain(">Access</a>", page);
        Assert.Contains("<a href=\"/instellingen/toegang\" title=\"Access\">", page);
    }

    [Fact]
    public async Task The_row_of_a_calculated_reserve_saves_what_is_set_aside()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        Calculate(reserve);
        var row = await Page(browser, $"/budget?regel={reserve}");
        Assert.DoesNotContain("name=\"Amount\"", Block(row, reserve));

        var saved = await PostPot(browser, reserve, ("SetAside", "150"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(new ReserveStart(Today, 150m), Balances.ReserveStarts()[reserve]);
    }

    [Fact]
    public async Task The_row_of_a_calculated_reserve_refuses_a_wrong_set_aside_amount_at_its_field()
    {
        var browser = await SignedIn();
        var reserve = Add("Repairs", LineKind.Reserve, 200m, Rhythm.Yearly);
        Calculate(reserve);

        var page = await Read(await PostPot(browser, reserve, ("SetAside", "much")));

        Assert.Contains("aria-invalid=\"true\"", Field(page, "SetAside"));
        Assert.Contains("<span class=\"error\">This is not an amount.", page);
        Assert.Empty(Balances.ReserveStarts());
    }

    [Fact]
    public async Task The_row_of_a_calculated_yearly_bill_saves_its_month()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        Calculate(bill);

        var saved = await PostPot(browser, bill, ("Month", "4"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(4, Balances.DueMonths()[bill]);
    }

    [Fact]
    public async Task A_wrong_value_on_a_row_that_is_behind_shows_what_is_stored()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        await Choose(browser, bill, "3");

        var page = await Read(await TemporaryHost.Submit(browser, "/budget", "/budget?van=joint&handler=Pot",
            ("Line", $"{bill}"), ("PotSeen", "0"), ("Month", "13")));

        Assert.Contains("was changed while you were busy. Nothing is saved.", page);
        Assert.Contains("<option value=\"3\" selected", page);
    }

    [Fact]
    public async Task The_message_names_the_rhythm_that_is_saved_with_the_month()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);

        var shown = await Page(browser, await SaveRow(browser, bill, ("Every", "2"), ("Month", "4")));

        Assert.Contains("Every 2 years in April", shown);
    }

    [Fact]
    public async Task A_row_says_that_only_the_amount_is_saved_when_the_month_changed_meanwhile()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        Budget.Written += () => Balances.Save(
            new PotSettings(300m, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?>()), Balances.Revision);

        var shown = await Page(browser, await SaveRow(browser, bill, ("Amount", "660"), ("Month", "4")));

        Assert.Contains("The month and the set aside amount were changed meanwhile and are not saved", shown);
        Assert.Empty(Balances.DueMonths());
        Assert.Equal(660m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);
    }

    [Fact]
    public async Task An_Undo_in_the_row_says_when_only_the_amount_is_undone()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        var saved = await Page(browser, await SaveRow(browser, bill, ("Amount", "660"), ("Month", "4")));
        ChooseDuringTheNextWrite(bill, 5);

        var shown = await Page(browser, await Undo(browser, saved));

        Assert.Contains("The month and the set aside amount were changed meanwhile and are not undone", shown);
        Assert.Equal(5, Balances.DueMonths()[bill]);
        Assert.Equal(600m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);
    }

    [Fact]
    public async Task An_Undo_of_Update_all_amounts_says_when_only_the_amounts_are_undone()
    {
        var browser = await SignedIn();
        var bill = Add("Insurance", LineKind.Bill, 600m, Rhythm.Yearly);
        var saved = await Page(browser, (await UpdateBoth(browser, bill)).Headers.Location!.ToString());
        ChooseDuringTheNextWrite(bill, 5);

        var shown = await Page(browser, await Undo(browser, saved));

        Assert.Contains("The amounts are undone. The months are not", shown);
        Assert.Equal(5, Balances.DueMonths()[bill]);
        Assert.Equal(600m, Budget.Lines().Single().On(new DateOnly(2027, 2, 1))!.Amount);
    }

    private void ChooseDuringTheNextWrite(long line, int month) => Budget.Written += () => Balances.Save(
        new PotSettings(null, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?> { [line] = month }),
        Balances.Revision);

    private void Calculate(long line) => Budget.UseCalculation(line,
        new Calculation([new CalcRow("Water", "Supply", null, CalcKind.PerMonth, 25m, null, null, null, null)],
            new Dictionary<string, decimal>()),
        Rhythm.Yearly, new DateOnly(2026, 12, 1), User);

    private async Task<HttpResponseMessage> PostPot(HttpClient browser, long line, params (string Name, string Value)[] changes)
    {
        var page = await Page(browser, $"/budget?van=joint&regel={line}");
        var form = Regex.Match(Block(page, line), "<form method=\"post\" action=\"([^\"]*handler=Pot[^\"]*)\">(.*?)</form>",
            RegexOptions.Singleline);
        Assert.True(form.Success, "The row has no form for the month and what is set aside.");
        var fields = Regex.Matches(form.Groups[2].Value, "<input[^>]*>")
            .Select(input => input.Value)
            .Where(input => !input.Contains("__Request") && !input.Contains("checkbox"))
            .ToDictionary(input => Attribute(input, "name"), input => Attribute(input, "value"));
        foreach (var (name, value) in changes)
            fields[name] = value;

        return await TemporaryHost.Submit(browser, "/budget", form.Groups[1].Value,
            [.. fields.Select(field => (field.Key, field.Value))]);
    }

    private static string Block(string page, long line)
    {
        var start = page.IndexOf($"id=\"regel-{line}\"", StringComparison.Ordinal);
        return page[start..page.IndexOf("</details>", start, StringComparison.Ordinal)];
    }

    private long Add(string name, LineKind kind, decimal amount, Rhythm rhythm) => Budget.AddLine(
        new NewLine("joint", "Home", name, null, kind, new AmountVersion(amount, rhythm, null)), User);

    private long AddOwnReserve(string name, bool through) => Budget.AddLine(new NewLine("Sam", "Care", name, null,
        LineKind.Reserve, new AmountVersion(120m, Rhythm.Yearly, null), through), User);

    private void AddBalance()
    {
        var account = Transactions.AddAccount("NL00TEST0123456789", "Bills", AccountKind.Bills, "joint");
        Balances.Add(new Balance(account, Today, 1000m, User));
    }

    private void Pay(long line, DateOnly date, decimal amount = -300m, string reference = "")
    {
        if (Transactions.Accounts().Count == 0)
            Transactions.AddAccount("NL00TEST0123456789", "Bills", AccountKind.Bills, "joint");
        var payment = Transactions.Import(
            [new BankTransaction("NL00TEST0123456789", reference.Length > 0 ? reference : $"P{line}", date, amount, "",
                "Voorbeeld", "", "", null, null)],
            "knab.csv", User).Added.Single();
        Transactions.Place(payment.Id, new Placement.OnLines([(line, amount)]), new PlacedBy.Person(User));
    }

    private async Task<string> Choose(HttpClient browser, long line, string month)
    {
        var saved = await TemporaryHost.Submit(browser, "/budget", $"/budget?van=joint&handler=Pot",
            ("Line", $"{line}"), ("PotSeen", $"{Balances.Revision}"), ("Month", month));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        return saved.Headers.Location!.ToString();
    }

    private async Task<HttpResponseMessage> PostRow(HttpClient browser, long line, params (string Name, string Value)[] changes)
    {
        var page = await Page(browser, $"/budget?van=joint&regel={line}");
        var start = page.IndexOf($"id=\"regel-{line}\"", StringComparison.Ordinal);
        var row = page[start..page.IndexOf("</form>", start, StringComparison.Ordinal)];
        var fields = Regex.Matches(row, "<input[^>]*>")
            .Select(input => input.Value)
            .Where(input => !input.Contains("__Request") && !input.Contains("checkbox"))
            .ToDictionary(input => Attribute(input, "name"), input => Attribute(input, "value"));
        fields["Unit"] = Regex.Match(row, "<option value=\"([a-z]+)\" selected").Groups[1].Value;
        foreach (var (name, value) in changes)
            fields[name] = value;

        return await TemporaryHost.Submit(browser, "/budget", $"/budget?van=joint#regel-{line}",
            [.. fields.Select(field => (field.Key, field.Value))]);
    }

    private async Task<string> SaveRow(HttpClient browser, long line, params (string Name, string Value)[] changes)
    {
        var saved = await PostRow(browser, line, changes);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        return saved.Headers.Location!.ToString();
    }

    private static Task<HttpResponseMessage> SaveBuffer(HttpClient browser, string seen, string amount) =>
        TemporaryHost.Submit(browser, Accounts, $"{Accounts}?handler=Buffer", ("seen", seen), ("buffer", amount));

    private static async Task<string> Undo(HttpClient browser, string saved)
    {
        var response = await PostUndo(browser, saved);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    private static async Task<HttpResponseMessage> UpdateBoth(HttpClient browser, long bill)
    {
        const string update = "/budget/bijwerken";
        var page = await Page(browser, update);
        return await TemporaryHost.Submit(browser, update, $"{update}?handler=Save",
            ("Seen", Value(page, "Seen")), ("PotSeen", Value(page, "PotSeen")), ("Shown", "2027-01-01"),
            ("From", "2027-01-01"), ("Tab", "joint"), ($"a{bill}", "660,00"), ($"w{bill}", "60000;12;0"), ($"o{bill}", ""),
            ($"m{bill}", "6"));
    }

    private static async Task<HttpResponseMessage> PostUndo(HttpClient browser, string saved)
    {
        var form = Regex.Match(saved, "<form method=\"post\" action=\"([^\"]*handler=Undo[^\"]*)\">(.*?)</form>",
            RegexOptions.Singleline);
        Assert.True(form.Success, "The message has no Undo.");
        var fields = Regex.Matches(form.Groups[2].Value, "<input type=\"hidden\" name=\"(change|open)\" value=\"([^\"]*)\">")
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value));
        return await TemporaryHost.Submit(browser, "/budget", form.Groups[1].Value, [.. fields]);
    }

    private static string Field(string page, string name) => Regex.Match(page, $"<input[^>]*name=\"{name}\"[^>]*>").Value;

    private static string Value(string page, string name) => Attribute(Field(page, name), "value");

    private static string Attribute(string tag, string name) => Regex.Match(tag, $" {name}=\"([^\"]*)\"").Groups[1].Value;

    private static async Task<string> Page(HttpClient browser, string path) => await Read(await browser.GetAsync(path));

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        return browser;
    }
}
