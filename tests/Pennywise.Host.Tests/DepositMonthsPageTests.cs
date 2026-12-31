using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class DepositMonthsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private const string Joint = "NL00TEST0123456789";
    private const string Kim = "NL00TEST0000000002";
    private const string Robin = "NL00TEST0000000003";
    private const string Together = "/transacties/samen";
    private const string Questions = "/transacties/vragen";

    private readonly TemporaryHost _host = new();
    private readonly Clock _clock = new();
    private int _references;

    public DepositMonthsPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task A_year_of_two_persons_is_two_ticks_and_one_press()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Concat(Year("Robin Voorbeeld", Robin, 400)));

        var listed = await Get(browser, Together);

        Assert.Contains("Kim: 12 deposits, January to December", listed);
        Assert.Contains("Robin: 12 deposits, January to December", listed);
        Assert.Contains("2 groups, 24 payments in this list.", listed);
        var shown = Values(listed);
        Assert.Equal(2, shown.Count);

        var saved = await Press(browser, shown, shown);

        Assert.Contains("Saved: 24 deposits, 24 payments placed.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Equal(24, Store.Payments().Count(payment => payment.Parts is [{ DepositPerson: not null }]));

        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        var undone = await Follow(browser, await TemporaryHost.Submit(browser, Together, $"{Together}?handler=Undo", ("key", key)));

        Assert.Contains("Undone: the payments are as they were.", undone);
        Assert.Equal(24, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_person_without_a_tick_stays_questions_and_is_not_listed_again()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Concat(Year("Robin Voorbeeld", Robin, 400)));
        var shown = Values(await Get(browser, Together));

        var saved = await Press(browser, shown, [shown[0]]);

        Assert.Contains("Saved: 12 deposits, 12 payments placed.", saved);
        Assert.Contains("1 group without a tick: its open payments are questions.", saved);
        Assert.Contains("There is nothing to put together.", saved);
        Assert.Equal(12, Store.Unplaced().Count);
    }

    [Fact]
    public async Task The_deposit_page_names_the_missing_month_and_only_a_real_difference()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Where(row => row.Date.Month != 3)
            .Select(row => row.Date.Month == 5 ? row with { Amount = 599.60m } : row)
            .Select(row => row.Date.Month == 6 ? row with { Amount = 550 } : row));
        await PressAll(browser);

        var page = await Get(browser, "/budget/inleg");

        var april = Between(page, ">April 2026</a></h3>", "<h3>");
        Assert.Contains("not received yet", Between(april, "<bdi>Kim</bdi>", "</div>"));
        Assert.Contains("€ 50,00 less", Between(page, ">July 2026</a></h3>", "<h3>"));
        Assert.DoesNotContain("€ 0,40", page);
        var total = Between(page, "<h3>Total of 2026</h3>", "</section>");
        Assert.Contains("<bdi>Kim</bdi></span><span class=\"n\">€ 7.200<small>,00</small></span><span class=\"n\">€ 6.549<small>,60</small></span><span class=\"n\">€ 650,40 less</span>", total);
    }

    [Fact]
    public async Task A_deposit_has_the_words_of_the_bank_next_to_it()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));

        var listed = await Get(browser, Together);
        await PressAll(browser);
        var page = await Get(browser, "/budget/inleg");

        Assert.Contains("<summary>What the bank says</summary>", listed);
        Assert.Contains($"<dd>{Kim}</dd>", listed);
        Assert.Contains("<summary>What the bank says</summary>", page);
        Assert.Contains($"<dd>{Kim}</dd>", page);
    }

    [Fact]
    public async Task The_deposit_page_shows_one_year_at_a_time()
    {
        var browser = await SignedIn();
        Import(new DateOnly[] { new(2025, 11, 1), new(2025, 12, 1), new(2026, 2, 1), new(2026, 3, 1) }
            .Select(month => Row(month.AddDays(-4), 600, "Kim Voorbeeld", Kim)));
        await PressAll(browser);

        var current = await Get(browser, "/budget/inleg");
        var earlier = await Get(browser, "/budget/inleg?jaar=2025");

        Assert.Contains("href=\"/budget/inleg?jaar=2025\"", current);
        Assert.Contains("href=\"/budget/inleg?jaar=2026\"", current);
        Assert.Contains("<h2>Deposits of 2026</h2>", current);
        Assert.Contains(">January 2026</a></h3>", current);
        Assert.DoesNotContain("2025</a></h3>", current);

        Assert.Contains("<h2>Deposits of 2025</h2>", earlier);
        Assert.Contains(">November 2025</a></h3>", earlier);
        Assert.Contains(">December 2025</a></h3>", earlier);
        Assert.DoesNotContain("2026</a></h3>", earlier);
        var total = Between(earlier, "<h3>Total of 2025</h3>", "</section>");
        Assert.Contains("<span class=\"n\">€ 1.200<small>,00</small></span><span class=\"n\">€ 1.200<small>,00</small></span>", total);

        Assert.Contains("<h2>Deposits of 2026</h2>", await Get(browser, "/budget/inleg?jaar=1999"));
    }

    [Fact]
    public async Task A_refused_group_keeps_the_deposits_of_the_same_press_open()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Concat([
            Row(new(2026, 3, 2), -75, "Tickets", "NL00TEST0000000004"),
            Row(new(2026, 3, 2), 75, "Noor", "NL00TEST0000000005"),
        ]));
        var shown = Values(await Get(browser, Together));
        Assert.Equal(2, shown.Count);
        Execute("CREATE TRIGGER taken AFTER INSERT ON allocation WHEN NEW.deposit_person IS NOT NULL BEGIN " +
            "INSERT INTO allocation(transaction_id, cents, outside_reason, placed_by_user) " +
            "SELECT id, cents, 'gift', 'somebody' FROM bank_transaction WHERE counter_name = 'Tickets' " +
            "AND id NOT IN (SELECT transaction_id FROM allocation); END");

        var response = await TemporaryHost.Submit(browser, Together, Together,
            shown.SelectMany(value => new[] { ("shown", value), ("ticked", value) }).ToArray());

        Assert.Contains("Nothing is settled: one of these payments is placed already.",
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Equal(14, Store.Unplaced().Count);
    }

    [Fact]
    public async Task Undo_after_a_change_of_a_deposit_changes_nothing()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var shown = Values(await Get(browser, Together));
        var saved = await Press(browser, shown, shown);
        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Store.Place(Store.Payments()[0].Id, new Placement.Outside("gift"), new PlacedBy.Person(User));

        var refused = await Follow(browser,
            await TemporaryHost.Submit(browser, Together, $"{Together}?handler=Undo", ("key", key)));

        Assert.Contains("Not undone: somebody changed a deposit after it. Nothing is changed.", refused);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_person_without_a_tick_is_not_the_best_fit_of_the_question()
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 12, 2), 600, "Kim Voorbeeld", Kim)]);
        await Press(browser, Values(await Get(browser, Together)), []);

        var asked = await Get(browser, Questions);

        Assert.Contains("Monthly deposit of", asked);
        Assert.DoesNotContain("Fits best", asked);
    }

    [Fact]
    public async Task Undoing_the_answer_gives_the_account_back_to_the_earlier_person()
    {
        var browser = await SignedIn();
        Store.KeepPersonAccount(Kim, "Kim", User);
        Import([Row(new(2026, 12, 2), 600, "K Voorbeeld", Kim)]);
        var saved = await Answer(browser, ("ids", $"{Store.Unplaced().Single().Id}"), ("Other", "deposit:Robin"));
        Assert.Equal([new PersonAccount(Kim, "Robin")], Store.PersonAccounts());
        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;

        await TemporaryHost.Submit(browser, Questions, $"{Questions}?handler=Undo", ("key", key));

        Assert.Equal([new PersonAccount(Kim, "Kim")], Store.PersonAccounts());
    }

    [Fact]
    public async Task A_change_of_a_share_says_from_which_month_until_the_new_amount_has_come_in()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        await PressAll(browser);
        Assert.DoesNotContain("change the standing order", await Get(browser, "/"));

        Budget.ChangeAmount(Budget.Lines().Single().Id, new AmountVersion(1100, Rhythm.Monthly, new(2027, 1, 1)), null, User);
        const string sentence = "From January <bdi>Kim</bdi> deposits € 660,00 in place of € 600,00: change the standing order.";

        Assert.Contains(sentence, await Get(browser, "/"));
        Assert.Contains(sentence, await Get(browser, "/budget/inleg"));

        Import([Row(new(2026, 12, 28), 660, "Kim Voorbeeld", Kim)]);

        Assert.DoesNotContain("change the standing order", await Get(browser, "/"));
        Assert.DoesNotContain("change the standing order", await Get(browser, "/budget/inleg"));

        await PressAll(browser);

        Assert.DoesNotContain("change the standing order", await Get(browser, "/"));
        Assert.DoesNotContain("change the standing order", await Get(browser, "/budget/inleg"));
    }

    [Fact]
    public async Task A_share_that_ends_says_to_stop_the_standing_order()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        await PressAll(browser);

        Budget.AddIncome(new Income("Kim", 0, new(2027, 1, 1)), User);
        const string sentence = "From January <bdi>Kim</bdi> deposits nothing in place of € 600,00: stop the standing order.";

        Assert.Contains(sentence, await Get(browser, "/"));
        Assert.Contains(sentence, await Get(browser, "/budget/inleg"));
    }

    [Fact]
    public async Task A_year_without_deposits_between_two_years_can_be_opened()
    {
        var browser = await SignedIn();
        Import([Row(new(2024, 3, 1), 600, "Kim Voorbeeld", Kim), Row(new(2026, 3, 1), 600, "Kim Voorbeeld", Kim)]);
        await PressAll(browser);

        Assert.Contains("href=\"/budget/inleg?jaar=2025\"", await Get(browser, "/budget/inleg"));
        var empty = await Get(browser, "/budget/inleg?jaar=2025");

        Assert.Contains("<h2>Deposits of 2025</h2>", empty);
        Assert.Contains("not received yet", Between(empty, ">January 2025</a></h3>", "<h3>"));
    }

    [Theory]
    [InlineData("Other", "deposit:Robin")]
    [InlineData("Lines", "1")]
    public async Task A_deposit_with_a_second_kind_of_answer_saves_nothing(string field, string value)
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 12, 2), 600, "K Voorbeeld", Kim)]);

        var response = await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{Store.Unplaced().Single().Id}"), ("Other", "deposit:Kim"), (field, value));

        Assert.Contains("You filled in more than one kind of payment.",
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Single(Store.Unplaced());
        Assert.Empty(Store.PersonAccounts());
    }

    [Fact]
    public async Task The_overview_names_a_late_deposit_but_not_one_that_waits_for_its_tick()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Where(row => row.Date.Month is 9 or 10));
        await PressAll(browser);
        const string late = "The deposit of <bdi>Kim</bdi> for December is not received yet.";

        Assert.Contains(late, await Get(browser, "/"));

        Import([Row(new(2026, 11, 27), 600, "Kim Voorbeeld", Kim)]);

        Assert.DoesNotContain(late, await Get(browser, "/"));
        Assert.Contains("waiting for your tick", await Get(browser, "/budget/inleg"));
    }

    [Fact]
    public async Task A_question_offers_the_monthly_deposit_first_and_learns_whose_account_it_is()
    {
        var browser = await SignedIn();
        Import(Year("K Voorbeeld", Kim, 600).Where(row => row.Date.Month >= 10));

        var asked = await Get(browser, Questions);

        Assert.Contains("Monthly deposit of Kim", asked);
        Assert.DoesNotContain("Fits best", asked);

        var ids = string.Join(',', Store.Unplaced().Select(payment => payment.Id));
        var saved = await Answer(browser, ("ids", ids), ("Other", "deposit:Kim"), ("Always", "true"));

        Assert.Contains("as the deposit of Kim", saved);
        Assert.Contains("is a deposit of Kim", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Equal([new PersonAccount(Kim, "Kim")], Store.PersonAccounts());

        Import([Row(new(2026, 12, 28), 600, "K Voorbeeld", Kim)]);
        var next = await Get(browser, Questions);

        Assert.Contains("<h2>Fits best</h2>", next);
        Assert.Contains("<span>Monthly deposit of <bdi>Kim</bdi><small class=\"where muted\">the same as the share</small>", next);
    }

    [Fact]
    public async Task Undoing_the_answer_forgets_the_account_again()
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 12, 2), 600, "K Voorbeeld", Kim)]);
        var saved = await Answer(browser, ("ids", $"{Store.Unplaced().Single().Id}"), ("Other", "deposit:Kim"));
        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;

        await TemporaryHost.Submit(browser, Questions, $"{Questions}?handler=Undo", ("key", key));

        Assert.Empty(Store.PersonAccounts());
        Assert.Single(Store.Unplaced());
    }

    [Theory]
    [InlineData("deposit:Noor", 600, "This cannot be a deposit.")]
    [InlineData("deposit:Kim", -600, "This cannot be a deposit.")]
    public async Task A_deposit_that_is_not_possible_saves_nothing(string other, int amount, string message)
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 12, 2), amount, "K Voorbeeld", Kim)]);

        var response = await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{Store.Unplaced().Single().Id}"), ("Other", other));

        Assert.Contains(message, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Single(Store.Unplaced());
        Assert.Empty(Store.PersonAccounts());
    }

    private void Execute(string sql)
    {
        using var connection = _host.Services.GetRequiredService<Database>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task Undoing_keeps_the_account_while_another_deposit_of_the_person_comes_from_it()
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 11, 2), 600, "K Voorbeeld", Kim)]);
        var saved = await Answer(browser, ("ids", $"{Store.Unplaced().Single().Id}"), ("Other", "deposit:Kim"));
        var key = Regex.Match(saved, "name=\"key\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Import([Row(new(2026, 12, 2), 600, "K Voorbeeld", Kim)]);
        await Answer(browser, ("ids", $"{Store.Unplaced().Single().Id}"), ("Other", "deposit:Kim"));

        await TemporaryHost.Submit(browser, Questions, $"{Questions}?handler=Undo", ("key", key));

        Assert.Single(Store.Unplaced());
        Assert.Equal([new PersonAccount(Kim, "Kim")], Store.PersonAccounts());
    }

    [Fact]
    public async Task A_repayment_near_the_share_is_listed_as_a_repayment_and_not_as_a_deposit()
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 12, 1), -600, "Kim Voorbeeld", Kim)]);
        _host.Services.GetRequiredService<SettlementStore>().PaidFor(Store.Unplaced().Single().Id, "Kim", User);
        Import([Row(new(2026, 12, 2), 600, "Kim Voorbeeld", Kim)]);

        var listed = await Get(browser, Together);

        Assert.Contains("1 group, 2 payments in this list.", listed);
        Assert.DoesNotContain("Kim: 1 deposit", listed);
        Assert.DoesNotContain("value=\"deposits:", listed);
    }

    [Fact]
    public async Task A_deposit_that_also_fits_an_outgoing_payment_is_listed_once()
    {
        var browser = await SignedIn();
        Import(
        [
            Row(new(2026, 12, 1), -600, "Kim Voorbeeld", Kim),
            Row(new(2026, 12, 2), 600, "Kim Voorbeeld", Kim),
        ]);

        var listed = await Get(browser, Together);

        Assert.Contains("1 group, 1 payment in this list.", listed);
        Assert.Contains("Kim: 1 deposit, December", listed);
        Assert.StartsWith("deposits:Kim:", Assert.Single(Values(listed)));
    }

    [Fact]
    public async Task The_own_costs_in_joint_bills_are_part_of_what_a_person_should_deposit()
    {
        var browser = await SignedIn();
        Budget.AddLine(new NewLine("Kim", "Insurance", "Glasses", null, LineKind.Bill,
            new AmountVersion(30, Rhythm.Monthly, null), true), User);
        Import([Row(new(2026, 12, 2), 600, "Kim Voorbeeld", Kim), Row(new(2026, 12, 3), 30, "Kim Voorbeeld", Kim)]);
        await PressAll(browser);

        var page = await Get(browser, "/budget/inleg");

        var cell = Between(Between(page, ">December 2026</a></h3>", "<h3>"), "<bdi>Kim</bdi>", "</summary>");
        Assert.Equal(2, Regex.Matches(cell, "€ 630<small>,00</small>").Count);
        Assert.DoesNotContain("change the standing order", page);
    }

    private IEnumerable<BankTransaction> Year(string holder, string number, decimal amount) =>
        Enumerable.Range(1, 12).Select(month => Row(new DateOnly(2026, month, 1).AddDays(-4), amount, holder, number));

    private BankTransaction Row(DateOnly date, decimal amount, string holder, string number) =>
        new(Joint, $"ref-{++_references}", date, amount, number, holder, "Transfer", "", null, null);

    private void Import(IEnumerable<BankTransaction> rows) => Store.Import(rows.ToList(), "knab.csv", User);

    private async Task PressAll(HttpClient browser)
    {
        var shown = Values(await Get(browser, Together));
        await Press(browser, shown, shown);
    }

    private static List<string> Values(string page) => Regex.Matches(page, "name=\"shown\" value=\"([^\"]+)\"")
        .Select(match => match.Groups[1].Value)
        .ToList();

    private static async Task<string> Press(HttpClient browser, List<string> shown, List<string> ticked) =>
        await Follow(browser, await TemporaryHost.Submit(browser, Together, Together,
            shown.Select(value => ("shown", value)).Concat(ticked.Select(value => ("ticked", value))).ToArray()));

    private static async Task<string> Answer(HttpClient browser, params (string, string)[] fields) =>
        await Follow(browser, await TemporaryHost.Submit(browser, Questions, Questions, fields));

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Get(browser, response.Headers.Location!.ToString());
    }

    private static string Between(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, from);
        start += from.Length;
        var end = text.IndexOf(to, start, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path)).ReplaceLineEndings("\n");

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(new DateOnly(2026, 12, 30), new TimeOnly(12, 0), TimeSpan.Zero);
        Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        Budget.AddLine(new NewLine("joint", "Home", "Rent", null, LineKind.Bill,
            new AmountVersion(1000, Rhythm.Monthly, null)), User);
        Budget.AddIncome(new Income("Kim", 3000, null), User);
        Budget.AddIncome(new Income("Robin", 2000, null), User);
        return browser;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset? Fixed { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
    }
}
