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
    public async Task The_deposits_of_a_person_are_one_row_with_one_answer_for_all_months()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Concat(Year("Robin Voorbeeld", Robin, 400))
            .Select(row => row.Date.Month == 2 && row.CounterAccount == Robin ? row with { Amount = 380 } : row));

        var listed = await Get(browser, Together);

        Assert.Contains("<h2>Monthly deposit</h2>", listed);
        Assert.Contains("<bdi>Kim</bdi></span><span class=\"when\">12 months</span><span class=\"n\">+ € 600<small>,00</small>", listed);
        Assert.Contains("<span class=\"n\">from € 380<small>,00</small> to € 400<small>,00</small></span>", listed);
        Assert.Contains(">Yes, all 12</button>", listed);
        Assert.Contains("<details class=\"more\">", listed);
        Assert.Equal(2, Regex.Matches(listed, "<summary>What the bank says</summary>").Count);
        Assert.Equal(24, Store.Unplaced().Count);

        var saved = await TogetherForms.Yes(browser, TogetherForms.Ask(listed, "Kim: 12 deposits, January to December"));

        Assert.Contains("<bdi>Kim, 12 months: monthly deposit</bdi>", saved);
        Assert.Equal(12, Store.Unplaced().Count);
        Assert.Equal(12, Store.Payments().Count(payment => payment.Parts is [{ DepositPerson: "Kim" }]));

        var undone = await TogetherForms.Undo(browser, saved, "Kim, 12 months");

        Assert.Equal(24, Store.Unplaced().Count);
        Assert.Contains(">Yes, all 12</button>", undone);
    }

    [Fact]
    public async Task One_month_can_be_a_question_and_the_rest_deposits()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var march = TogetherForms.Ask(await Get(browser, Together), "Kim, March");

        var one = await TogetherForms.No(browser, march);

        Assert.Contains("March: back to the questions", one);
        Assert.Contains("<details class=\"more\" open=\"open\">", one);
        Assert.Contains(">Yes, all 11</button>", one);
        Assert.Equal(12, Store.Unplaced().Count);

        var rest = await TogetherForms.Yes(browser, TogetherForms.Ask(one, "Kim: 11 deposits, January to December"));

        Assert.Equal(new DateOnly(2026, 3, 1).AddDays(-4), Store.Unplaced().Single().Transaction.Date);
        Assert.Contains("Nothing is left to answer here.", rest);

        var undone = await TogetherForms.Undo(browser, rest, "Kim, March");

        Assert.Equal("Kim, March", Assert.Single(TogetherForms.Asks(undone), ask => ask.Month is not null).Label);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    public async Task Undo_at_one_month_of_the_answer_for_all_months_takes_back_only_that_month(string answer)
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var march = TogetherForms.Ask(await Get(browser, Together), "Kim, March");
        var one = await TogetherForms.No(browser, march);
        var all = TogetherForms.Ask(one, "Kim: 11 deposits");
        var rest = await (answer == "yes" ? TogetherForms.Yes(browser, all) : TogetherForms.No(browser, all));
        var (unplaced, declined) = (Store.Unplaced().Count, Declined());

        var undone = await TogetherForms.Undo(browser, rest, "Kim, April");

        Assert.Equal(answer == "yes" ? unplaced + 1 : unplaced, Store.Unplaced().Count);
        Assert.Equal(answer == "yes" ? declined : declined - 1, Declined());
        Assert.Equal("Kim, April", Assert.Single(TogetherForms.Asks(undone), ask => ask.Month is not null).Label);
        Assert.Contains("aria-label=\"Undo Kim, May\"", undone);

        var again = await TogetherForms.Undo(browser, undone, "Kim, May");

        Assert.Equal(
            ["Kim, April", "Kim, May"],
            TogetherForms.Asks(again).Where(ask => ask.Month is not null).Select(ask => ask.Label));
    }

    [Fact]
    public async Task A_month_that_another_window_answered_stops_the_answer_for_all_months()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var all = TogetherForms.Ask(await Get(browser, Together), "Kim: 12");
        await TogetherForms.Yes(browser, TogetherForms.Ask(await Get(browser, Together), "Kim, March"));

        var response = await TemporaryHost.Submit(browser, Together, $"{Together}?handler=Answer",
            ("visit", all.Visit), ("item", all.Item), ("answer", "yes"), ("months", all.Months!));

        Assert.Equal($"{Together}?bezoek={all.Visit}#q0", response.Headers.Location!.ToString());
        var late = await Follow(browser, response);

        Assert.Equal(11, Store.Unplaced().Count);
        Assert.Contains("<p class=\"warning\" role=\"alert\"><strong>Nothing is saved: a month was answered already.</strong></p>", late);
        Assert.Contains("March: answered already", late);
        Assert.Contains(">Yes, all 11</button>", late);
    }

    [Fact]
    public async Task A_second_undo_of_the_same_month_changes_nothing()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var one = await TogetherForms.No(browser, TogetherForms.Ask(await Get(browser, Together), "Kim, March"));
        var rest = await TogetherForms.Yes(browser, TogetherForms.Ask(one, "Kim: 11 deposits"));
        await TogetherForms.Undo(browser, rest, "Kim, April");

        var twice = await TogetherForms.Undo(browser, rest, "Kim, April");

        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Equal("Kim, April", Assert.Single(TogetherForms.Asks(twice), ask => ask.Month is not null).Label);
        Assert.Contains("aria-label=\"Undo Kim, May\"", twice);
    }

    [Theory]
    [InlineData("yes", "monthly deposit")]
    [InlineData("no", "back to the questions")]
    public async Task A_second_click_on_the_answer_for_all_months_shows_no_alert(string answer, string meaning)
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var all = TogetherForms.Ask(await Get(browser, Together), "Kim: 12");
        Task<string> Click() => answer == "yes" ? TogetherForms.Yes(browser, all) : TogetherForms.No(browser, all);
        await Click();

        var twice = await Click();

        Assert.Contains($"<bdi>Kim, 12 months: {meaning}</bdi>", twice);
        Assert.DoesNotContain("role=\"alert\"", twice);
    }

    [Fact]
    public async Task A_month_that_another_window_answered_first_says_so()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var march = TogetherForms.Ask(await Get(browser, Together), "Kim, March");
        await TogetherForms.No(browser, TogetherForms.Ask(await Get(browser, Together), "Kim, March"));

        var response = await TemporaryHost.Submit(browser, Together, $"{Together}?handler=Answer",
            ("visit", march.Visit), ("item", march.Item), ("answer", "yes"), ("month", march.Month!));

        Assert.Equal($"{Together}?bezoek={march.Visit}#q0", response.Headers.Location!.ToString());
        var late = await Follow(browser, response);

        Assert.Equal(12, Store.Unplaced().Count);
        Assert.Contains("<p class=\"warning\" role=\"alert\"><strong>Nothing is saved: March was answered already.</strong></p>", late);
    }

    [Fact]
    public async Task A_person_with_a_no_is_not_listed_again()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));

        await TogetherForms.No(browser, TogetherForms.Ask(await Get(browser, Together), "Kim: 12"));

        Assert.Contains("There is nothing to put together.", await Get(browser, Together));
        Assert.Equal(12, Store.Unplaced().Count);
    }

    [Fact]
    public async Task The_deposit_page_names_the_missing_month_and_only_a_real_difference()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Where(row => row.Date.Month != 3)
            .Select(row => row.Date.Month == 5 ? row with { Amount = 599.60m } : row)
            .Select(row => row.Date.Month == 6 ? row with { Amount = 550 } : row));
        await TogetherForms.YesToAll(browser);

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
        await TogetherForms.YesToAll(browser);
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
        await TogetherForms.YesToAll(browser);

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
    public async Task Undo_after_a_change_of_a_deposit_changes_nothing()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        var saved = await TogetherForms.Yes(browser, TogetherForms.Ask(await Get(browser, Together), "Kim: 12"));
        Store.Place(Store.Payments()[0].Id, new Placement.Outside("gift"), new PlacedBy.Person(User));

        var refused = await TogetherForms.Undo(browser, saved, "Kim, 12 months");

        Assert.Contains("Not undone: somebody changed a deposit after it. Nothing is changed.", WebUtility.HtmlDecode(refused));
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_person_with_a_no_is_still_asked_as_the_monthly_deposit_on_top()
    {
        var browser = await SignedIn();
        Import([Row(new(2026, 12, 2), 600, "Kim Voorbeeld", Kim)]);
        await TogetherForms.No(browser, TogetherForms.Ask(await Get(browser, Together), "Kim: 1 deposit"));

        var asked = await Get(browser, Questions);

        Assert.Contains("<h2>Fits best</h2>", asked);
        Assert.Contains("<span>Monthly deposit of <bdi>Kim</bdi>", asked);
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
        await TogetherForms.YesToAll(browser);
        Assert.DoesNotContain("Change the standing order", await Get(browser, "/"));

        Budget.ChangeAmount(Budget.Lines().Single().Id, new AmountVersion(1100, Rhythm.Monthly, new(2027, 1, 1)), null, User);
        const string title = "<h3>Change the standing order of Kim from January</h3>";
        const string amounts = "<bdi>Kim</bdi></span><span class=\"n\">€ 600,00</span><span class=\"n\">€ 660,00</span>";

        foreach (var page in new[] { await Get(browser, "/"), await Get(browser, "/budget/inleg") })
        {
            Assert.Contains(title, page);
            Assert.Contains(amounts, page);
        }

        Import([Row(new(2026, 12, 28), 660, "Kim Voorbeeld", Kim)]);

        Assert.DoesNotContain("Change the standing order", await Get(browser, "/"));
        Assert.DoesNotContain("Change the standing order", await Get(browser, "/budget/inleg"));

        await TogetherForms.YesToAll(browser);

        Assert.DoesNotContain("Change the standing order", await Get(browser, "/"));
        Assert.DoesNotContain("Change the standing order", await Get(browser, "/budget/inleg"));
    }

    [Fact]
    public async Task A_share_that_ends_says_to_stop_the_standing_order()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        await TogetherForms.YesToAll(browser);

        Budget.AddIncome(new Income("Kim", 0, new(2027, 1, 1)), User);
        foreach (var page in new[] { await Get(browser, "/"), await Get(browser, "/budget/inleg") })
        {
            Assert.Contains("<h3>Stop the standing order of Kim from January</h3>", page);
            Assert.Contains("<bdi>Kim</bdi></span><span class=\"n\">€ 600,00</span><span class=\"n\">nothing</span>", page);
        }
    }

    [Fact]
    public async Task A_year_without_deposits_between_two_years_can_be_opened()
    {
        var browser = await SignedIn();
        Import([Row(new(2024, 3, 1), 600, "Kim Voorbeeld", Kim), Row(new(2026, 3, 1), 600, "Kim Voorbeeld", Kim)]);
        await TogetherForms.YesToAll(browser);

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
    public async Task The_overview_names_a_late_deposit_but_not_one_that_waits_for_an_answer()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Where(row => row.Date.Month is 9 or 10));
        await TogetherForms.YesToAll(browser);
        const string late = "<h3>Not received yet: Kim, December</h3>";

        Assert.Contains(late, await Get(browser, "/"));

        Import([Row(new(2026, 11, 27), 600, "Kim Voorbeeld", Kim)]);

        Assert.DoesNotContain(late, await Get(browser, "/"));
        Assert.Contains("waiting for your answer", await Get(browser, "/budget/inleg"));
    }

    [Fact]
    public void Late_deposits_of_two_months_are_named_per_month()
    {
        DepositCell Cell(string person, int month) => new(person, new(2026, month, 1), 600, [], new(2026, 12, 31), new(2026, month, 1));

        var message = PageMessages.Late([Cell("Kim", 12), Cell("Kim", 11), Cell("Robin", 12)]);

        Assert.Equal("Not received yet: Kim, November; Kim and Robin, December", message.Title);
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
        var next = await Get(browser, $"{Questions}?vraag={Store.Unplaced().Single().Id}");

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

    private int Declined() => _host.Services.GetRequiredService<SettlementStore>().Declined().Count;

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

        Assert.Contains("1 question. Every answer", listed);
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

        Assert.Contains("1 question. Every answer", listed);
        var ask = Assert.Single(TogetherForms.Asks(listed));
        Assert.Equal("Kim: 1 deposit, December", ask.Label);
        Assert.StartsWith("deposits:Kim:", ask.Item);
    }

    [Fact]
    public async Task The_own_costs_in_joint_bills_are_part_of_what_a_person_should_deposit()
    {
        var browser = await SignedIn();
        Budget.AddLine(new NewLine("Kim", "Insurance", "Glasses", null, LineKind.Bill,
            new AmountVersion(30, Rhythm.Monthly, null), true), User);
        Import([Row(new(2026, 12, 2), 600, "Kim Voorbeeld", Kim), Row(new(2026, 12, 3), 30, "Kim Voorbeeld", Kim)]);
        await TogetherForms.YesToAll(browser);

        var page = await Get(browser, "/budget/inleg");

        var cell = Between(Between(page, ">December 2026</a></h3>", "<h3>"), "<bdi>Kim</bdi>", "</summary>");
        Assert.Equal(2, Regex.Matches(cell, "€ 630<small>,00</small>").Count);
        Assert.DoesNotContain("Change the standing order", page);
    }

    [Fact]
    public async Task Late_deposits_and_standing_orders_of_two_persons_are_said_in_rows()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Concat(Year("Robin Voorbeeld", Robin, 400))
            .Where(row => row.Date.Month is 9 or 10));
        await TogetherForms.YesToAll(browser);

        var late = await Get(browser, "/");

        Assert.Contains("<h3>Not received yet: Kim and Robin, December</h3>", late);

        Budget.ChangeAmount(Budget.Lines().Single().Id, new AmountVersion(1100, Rhythm.Monthly, new(2027, 1, 1)), null, User);

        foreach (var page in new[] { await Get(browser, "/"), await Get(browser, "/budget/inleg") })
        {
            Assert.Contains("<h3>Change 2 standing orders from January</h3>", page);
            Assert.Contains("<bdi>Kim</bdi></span><span class=\"n\">€ 600,00</span><span class=\"n\">€ 660,00</span>", page);
            Assert.Contains("<bdi>Robin</bdi></span><span class=\"n\">€ 400,00</span><span class=\"n\">€ 440,00</span>", page);
        }
    }

    [Fact]
    public async Task Standing_orders_that_start_in_different_months_say_the_month_in_each_row()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600).Concat(Year("Robin Voorbeeld", Robin, 400).Take(10)));
        await TogetherForms.YesToAll(browser);

        Budget.ChangeAmount(Budget.Lines().Single().Id, new AmountVersion(1100, Rhythm.Monthly, new(2026, 11, 1)), null, User);

        foreach (var page in new[] { await Get(browser, "/"), await Get(browser, "/budget/inleg") })
        {
            Assert.Contains("<h3>Change 2 standing orders</h3>", page);
            Assert.Contains("<bdi>Kim</bdi> <small>from January</small></span><span class=\"n\">€ 600,00</span><span class=\"n\">€ 660,00</span>", page);
            Assert.Contains("<bdi>Robin</bdi> <small>from November</small></span><span class=\"n\">€ 400,00</span><span class=\"n\">€ 440,00</span>", page);
        }
    }

    [Fact]
    public async Task One_standing_order_and_the_news_of_the_same_person_are_one_message()
    {
        var browser = await SignedIn();
        var glasses = Budget.AddLine(new NewLine("Kim", "Insurance", "Glasses", null, LineKind.Bill,
            new AmountVersion(30, Rhythm.Monthly, null), true), User);
        Import(Year("Kim Voorbeeld", Kim, 630));
        await TogetherForms.YesToAll(browser);
        Budget.ChangeAmount(glasses, new AmountVersion(40, Rhythm.Monthly, new(2027, 1, 1)), null, User);

        var start = await Get(browser, "/");

        var merged = Between(start, "<section class=\"news orders\">", "</section>");
        Assert.Contains("<h3>Change the standing order of Kim from January</h3>", merged);
        Assert.Contains("<bdi>Kim</bdi></span><span class=\"n\">€ 630,00</span><span class=\"n\">€ 640,00</span>", merged);
        Assert.Contains("<summary>Why: 1 change</summary>", merged);
        Assert.DoesNotContain("The deposit goes up", start);
    }

    [Fact]
    public async Task The_deposit_news_stays_apart_for_a_person_without_a_standing_order_or_a_known_deposit()
    {
        var browser = await SignedIn();
        Import(Year("Kim Voorbeeld", Kim, 600));
        await TogetherForms.YesToAll(browser);
        Budget.ChangeAmount(Budget.Lines().Single().Id, new AmountVersion(1100, Rhythm.Monthly, new(2027, 1, 1)), null, User);

        var start = await Get(browser, "/");

        Assert.DoesNotContain("<section class=\"news orders\">", start);
        Assert.Contains("<h3>Change the standing order of Kim from January</h3>", start);
        Assert.Contains("The deposit goes up from 1 January</a>", start);
        Assert.Contains("<bdi>Robin</bdi></span><span class=\"n was\">€ 400<small>,00</small></span>", start);
    }

    private IEnumerable<BankTransaction> Year(string holder, string number, decimal amount) =>
        Enumerable.Range(1, 12).Select(month => Row(new DateOnly(2026, month, 1).AddDays(-4), amount, holder, number));

    private BankTransaction Row(DateOnly date, decimal amount, string holder, string number) =>
        new(Joint, $"ref-{++_references}", date, amount, number, holder, "Transfer", "", null, null);

    private void Import(IEnumerable<BankTransaction> rows) => Store.Import(rows.ToList(), "knab.csv", User);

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
