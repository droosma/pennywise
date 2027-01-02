using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class AccountPurposePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/rekeningen";
    private const string Joint = "NL00TEST0123456789";
    private const string Food = "1000001";
    private const string User = "aad:test:sam";

    private readonly TemporaryHost _host = new();
    private int _references;
    private long _joint;
    private long _food;

    public AccountPurposePageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private Importer Importer => _host.Services.GetRequiredService<Importer>();

    [Fact]
    public async Task Twelve_transfers_count_on_the_line_after_the_page_showed_what_changes()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);

        var asked = await Read(browser, Page);
        var preview = await Answer(browser, ("lines", $"{line}"));

        Assert.Contains("What is this account for?", asked);
        Assert.Contains("12 transfers, together € 6.000,00, will count on Food.", preview);
        Assert.Empty(Store.Purposes());

        var saved = await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        Assert.Contains("12 transfers, together € 6.000,00, count on Food.", saved);
        Assert.Contains(">Undo</button>", saved);
        Assert.DoesNotContain("What is this account for?</strong>", saved);
        Assert.Equal(6000m, Spent(line));
        Assert.All(Enumerable.Range(1, 12), month => Assert.Equal(500m, Spent(line, month)));
        var page = await Read(browser, $"/budget/regel/{line}");
        Assert.Matches("<span>Paid</span><strong><a[^>]*>€ 6.000,00<", page);
        Assert.Contains("Paid through Food account.", page);
        var march = await Read(browser, $"/transacties?regel={line}&van=2026-03-01&tot=2026-03-31");
        Assert.Contains("1 payment on", march);
        Assert.Contains("€ 500,00", march);
    }

    [Fact]
    public async Task The_accounts_page_links_to_the_question_and_Save_answers_it_in_one_step()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        var id = Store.Accounts().Single(account => account.Name == "Food account").Id;

        var accounts = await Read(browser, "/rekeningen");
        Assert.Contains($"<a href=\"/transacties/rekeningen?change={id}#for-{id}\">What is it for?</a>", accounts);
        var asked = await Read(browser, $"/transacties/rekeningen?change={id}");
        Assert.Contains($"id=\"for-{id}\"", asked);
        Assert.Contains("<button name=\"confirmed\" value=\"true\">Save</button>", asked);

        var saved = await Answer(browser, ("id", $"{id}"), ("lines", $"{line}"), ("confirmed", "true"));

        Assert.Contains("Food account is for Food", saved);
        accounts = await Read(browser, "/rekeningen");
        Assert.DoesNotContain("What is it for?", accounts);
        Assert.Contains("for Food", accounts);
    }

    [Fact]
    public async Task The_link_opens_the_question_in_the_row_of_an_account_that_the_page_does_not_ask_about()
    {
        var browser = await Start();
        Line("Food");
        var id = Store.Accounts().Single(account => account.Name == "Food account").Id;

        Assert.Contains("What is it for?", await Read(browser, "/rekeningen"));
        var page = await Read(browser, $"/transacties/rekeningen?change={id}");

        Assert.Matches($"<details class=\"purpose\" id=\"for-{id}\" open(=\"[^\"]*\")?>", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, $"id=\"for-{id}\""));
    }

    [Fact]
    public async Task A_counted_transfer_is_listed_on_its_line_and_its_month_counts_it()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        Store.SetPurpose(_food, new AccountPurpose(_food, [line]), User);

        var page = await Read(browser, $"/budget/regel/{line}");
        var march = await Read(browser, $"/transacties?regel={line}&van=2026-03-01&tot=2026-03-31");

        foreach (var list in new[] { page, march })
        {
            Assert.Contains("March 2026<span class=\"n\">− € 500<small>,00", list);
            Assert.DoesNotContain("<span>Own account</span>", list);
            Assert.DoesNotContain("moved between own accounts", list);
            Assert.DoesNotContain("leave out moves", list);
        }
    }

    [Fact]
    public async Task Money_that_comes_back_lowers_the_line_and_taking_the_answer_away_restores_all()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        Import(Row(Joint, 6, 20, 40m, Food, "Food account"));
        var before = Numbers();

        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        Assert.Equal(5960m, Spent(line));
        Assert.Matches("<span>Own costs</span><strong><a[^>]*>€ 5.960,00<", await Read(browser, $"/budget/regel/{line}"));

        await Answer(browser, ("remove", "true"));

        Assert.Equal(0m, Spent(line));
        Assert.Equal(before, Numbers());
        Assert.Empty(Store.Purposes());
    }

    [Fact]
    public async Task A_saving_line_shows_put_aside_and_used_as_two_numbers()
    {
        var browser = await Start();
        var line = Line("Food", LineKind.Saving);
        TransferTwelveMonths(50m);
        Import(Row(Food, 12, 28, -88m, "NL00TEST0900000001", "Made Up Shop"));
        Store.Answer(
            [(Store.Unplaced().Single().Id, new Placement.OnLines([(line, -88m)]))], null, User);
        Store.SetPurpose(_food, new AccountPurpose(_food, [line]), User);
        Import(Row(Joint, 12, 1, 50m, Food, "Food account"));

        var page = await Read(browser, $"/budget/regel/{line}");

        Assert.Matches("<span>Used</span><strong><a[^>]*>€ 88,00<", page);
        Assert.Matches("<span>Put aside</span><strong><a[^>]*>€ 550,00<", page);
    }

    [Fact]
    public async Task A_payment_with_money_moved_back_counts_as_used_and_is_not_taken_from_put_aside()
    {
        var browser = await Start();
        var line = Line("Food", LineKind.Saving);
        TransferTwelveMonths(50m);
        Store.SetPurpose(_food, new AccountPurpose(_food, [line]), User);
        MoveBack(line);

        var page = await Read(browser, $"/budget/regel/{line}");

        Assert.Matches("<span>Used</span><strong><a[^>]*>€ 88,00<", page);
        Assert.Matches("<span>Put aside</span><strong><a[^>]*>€ 600,00<", page);
    }

    [Fact]
    public async Task From_the_first_date_of_a_statement_the_payments_count_and_no_month_counts_both()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        Import(Enumerable.Range(7, 6)
            .Select(month => Row(Food, month, 1, -450m, "NL00TEST0900000001", "Made Up Shop")).ToArray());

        var preview = await Answer(browser, ("lines", $"{line}"));
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "all");

        Assert.Contains("6 transfers, together € 3.000,00, will count on Food.", preview);
        Assert.Contains("Food account has its own statement from 1 July 2026.", preview);
        Assert.All(Enumerable.Range(1, 6), month => Assert.Equal(500m, Spent(line, month)));
        Assert.All(Enumerable.Range(7, 6), month => Assert.Equal(450m, Spent(line, month)));
        Assert.Contains("from 1 July 2026 the payments of its statement count", await Read(browser, $"/budget/regel/{line}"));
    }

    [Fact]
    public async Task Only_for_saving_changes_nothing_and_the_question_does_not_come_back()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        var before = Numbers();

        var saved = await Answer(browser, ("saving", "true"));
        var again = await Read(browser, Page);

        Assert.Contains("Food account is only for saving. Nothing changes in the budget.", saved);
        Assert.DoesNotContain("What is this account for?</strong>", again);
        Assert.Equal(before, Numbers());
        Assert.Equal(0m, Spent(line));
    }

    [Fact]
    public async Task Undo_of_the_answer_asks_the_question_again()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        var saved = await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        var undone = await Undo(browser, saved);

        Assert.Contains("Undone: the answer for Food account is as it was before.", undone);
        Assert.Contains("What is this account for?", undone);
        Assert.Equal(0m, Spent(line));
    }

    [Fact]
    public async Task An_answer_without_a_line_saves_nothing_and_says_what_to_do()
    {
        var browser = await Start();
        Line("Food");
        TransferTwelveMonths(500m);

        var refused = await Answer(browser);

        Assert.Contains("Choose a budget line for Food account, or Only for saving. Nothing is saved.", refused);
        Assert.Empty(Store.Purposes());
    }

    [Fact]
    public async Task All_open_payments_go_to_the_line_with_one_answer_and_later_files_follow()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        TransferTwelveMonths(500m);
        ImportShops(300, 40);

        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var asked = await Read(browser, Page);
        var questions = await Read(browser, "/transacties/vragen");

        Assert.Contains("300 payments of Food account are not placed yet. Put them all on Food?", asked);
        Assert.Contains("Food account <b>300</b></a>", questions);
        Assert.Empty(_host.Services.GetRequiredService<OpenQuestions>().Questions());
        Assert.Equal(300, Store.Unplaced().Count);

        var looked = await Read(browser, $"{Page}?look={_food}");
        var shops = Regex.Matches(looked, "<bdi>(Made Up Shop [a-zA-Z]+)</bdi>").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(40, shops.Count);
        Assert.Equal("Made Up Shop bn", shops[0]);

        var other = Store.Unplaced().First(row => row.Transaction.CounterName == "Made Up Shop bn");
        await Shop(browser, other.Id, $"line:{household}");
        var all = await Shops(browser, "all");

        Assert.Contains("are on Food. Later payments of Food account go there by themselves.", all);
        Assert.Empty(Store.Unplaced());
        var onHousehold = Store.Payments().Count(payment => payment.Parts.Any(part => part.LineId == household));
        Assert.Equal(7, onHousehold);

        Import(
            Row(Food, 12, 28, -10m, "", "Made Up Shop aa"),
            Row(Food, 12, 28, -11m, "", "Made Up Shop bn"),
            Row(Food, 12, 29, 4m, "", "Made Up Shop aa"));

        Assert.Empty(Store.Unplaced());
        var later = Store.Payments().TakeLast(3).Select(payment => (payment.Transaction.Amount, payment.Parts.Single().LineId))
            .OrderBy(payment => payment.Amount).ToList();
        Assert.Equal([(-11m, household), (-10m, line), (4m, line)], later);

        var undone = await Undo(browser, all);

        Assert.Contains("Undone: Pennywise asks again about the payments of Food account.", undone);
        Assert.Equal(295, Store.Unplaced().Count);
        Assert.All(Store.Payments().Where(payment => payment.Parts.Any(part => part.LineId == household)),
            payment => Assert.Equal("Made Up Shop bn", payment.Transaction.CounterName));
    }

    [Fact]
    public async Task A_refund_of_a_shop_lowers_the_line_and_transfers_count_nowhere_from_the_statement_on()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        Import(
            Row(Food, 1, 1, -100m, "", "Made Up Shop"),
            Row(Food, 1, 2, 15m, "", "Made Up Shop"));
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        await Shops(browser, "all");

        Assert.Equal(85m, Spent(line));
    }

    [Fact]
    public async Task No_makes_the_payments_ordinary_questions_and_places_nothing()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(6, 3);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        var saved = await Shops(browser, "no");
        Import(Row(Food, 12, 28, -10m, "", "Made Up Shop aa"));

        Assert.Contains("nothing of Food account is placed by itself", saved);
        Assert.Equal(7, Store.Unplaced().Count);
        Assert.NotEmpty(_host.Services.GetRequiredService<OpenQuestions>().Questions());
    }

    [Fact]
    public async Task With_two_lines_the_page_asks_for_each_shop()
    {
        var browser = await Start();
        var food = Line("Food");
        var household = Line("Household goods");
        TransferTwelveMonths(500m);
        ImportShops(4, 2);
        await Answer(browser, ("lines", $"{food}"), ("lines", $"{household}"), ("confirmed", "true"));

        var asked = await Read(browser, Page);
        var refused = await Shops(browser, "all");
        var first = Store.Unplaced().First();
        await Shop(browser, first.Id, $"line:{household}");

        Assert.Contains("so say for each shop which line it is.", asked);
        Assert.DoesNotContain("Yes, all", asked);
        Assert.Contains("Nothing is saved.", refused);
        Assert.Equal(2, Store.Unplaced().Count);

        Import(Row(Food, 12, 28, -10m, "", first.Transaction.CounterName));

        Assert.Equal(household, Store.Payments()[^1].Parts.Single().LineId);
    }

    [Fact]
    public async Task The_model_is_not_asked_about_an_account_before_the_answer_or_when_it_has_a_line()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        ImportShops(2, 2);
        var open = _host.Services.GetRequiredService<OpenQuestions>();

        Assert.Empty(open.ForModel());

        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "no");

        Assert.Empty(open.ForModel());

        await Answer(browser, ("saving", "true"));

        Assert.Equal(2, open.ForModel().Count);
    }

    [Fact]
    public async Task Payments_of_an_account_with_a_line_are_no_examples_for_the_model()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(2, 2);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "all");
        var open = _host.Services.GetRequiredService<OpenQuestions>();

        Assert.DoesNotContain(open.Examples(), payment => payment.AccountId == _food);
    }

    [Fact]
    public async Task Only_for_saving_after_a_line_says_that_the_payments_are_open_again()
    {
        var browser = await Start();
        var line = Line("Food");
        TransferTwelveMonths(500m);
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "all");

        var saved = await Answer(browser, ("saving", "true"));

        Assert.Contains("Its transfers no longer count on Food. 2 payments of Food account are open again.", saved);
        Assert.DoesNotContain("Nothing changes in the budget.", saved);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_later_payment_after_the_line_stopped_is_a_question()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "all");
        Budget.StopLine(line, new DateOnly(2026, 6, 1), User, null, Budget.Changes().Max(change => change.Id));

        Import(Row(Food, 7, 1, -10m, "", "Made Up Shop aa"));

        Assert.Single(Store.Unplaced());
        Assert.Single(_host.Services.GetRequiredService<OpenQuestions>().Questions());
    }

    [Fact]
    public async Task An_account_that_becomes_the_account_for_bills_places_nothing_and_the_answer_can_be_taken_away()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "all");
        Store.ChangeAccount(_food, "Food account", AccountKind.Bills, "joint");

        Import(Row(Food, 12, 28, -10m, "", "Made Up Shop aa"));
        var page = await Read(browser, Page);

        Assert.Single(Store.Unplaced());
        Assert.Single(_host.Services.GetRequiredService<OpenQuestions>().Questions());
        Assert.Contains("Food account was for Food.", page);
        Assert.Contains("Take the answer away", page);

        await Answer(browser, ("remove", "true"));

        Assert.Empty(Store.Purposes());
        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Fact]
    public async Task The_preview_leaves_out_money_moved_back_for_a_payment_on_the_saving_line()
    {
        var browser = await Start();
        var line = Line("Food", LineKind.Saving);
        TransferTwelveMonths(50m);
        MoveBack(line);

        var preview = await Answer(browser, ("lines", $"{line}"));
        var saved = await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        Assert.Contains("12 transfers, together € 600,00, will count on Food.", preview);
        Assert.DoesNotContain("back", preview[preview.IndexOf("What changes for", StringComparison.Ordinal)..]
            .Split("<details")[0]);
        Assert.DoesNotContain("lowers it", saved);
    }

    [Fact]
    public async Task Ticked_shops_go_on_one_line_with_one_press_and_one_Undo()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(4, 2);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var shops = Store.Unplaced().GroupBy(row => row.Transaction.CounterName).Select(shop => shop.First().Id).ToList();

        var saved = await Shop(browser, shops[0], $"line:{household}", ("payment", $"{shops[1]}"));

        Assert.Contains("Saved: 4 payments of 2 shops are on Household goods.", saved);
        Assert.Empty(Store.Unplaced());

        var undone = await Undo(browser, saved);

        Assert.Contains("Undone: the payments of 2 shops are not placed again.", undone);
        Assert.Equal(4, Store.Unplaced().Count);
    }

    [Fact]
    public async Task Undo_of_a_shop_answer_also_unplaces_what_the_new_rule_placed_on_another_account()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(2, 1);
        Import(Row(Joint, 3, 5, -10m, "", "Made Up Shop aa"));
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var saved = await Shop(browser, Store.Unplaced().First(one => one.AccountId == _food).Id, $"line:{household}");
        Assert.Empty(Store.Unplaced());

        var undone = await Undo(browser, saved);

        Assert.Contains("Undone: the payments of Made Up Shop aa are not placed again.", undone);
        Assert.Equal(3, Store.Unplaced().Count);
        Assert.Empty(_host.Services.GetRequiredService<RuleStore>().All());
    }

    [Fact]
    public async Task Undo_of_two_shops_says_that_only_a_part_is_undone_when_a_payment_of_one_changed()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(4, 2);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var shops = Store.Unplaced().GroupBy(row => row.Transaction.CounterName).Select(shop => shop.First().Id).ToList();
        var saved = await Shop(browser, shops[0], $"line:{household}", ("payment", $"{shops[1]}"));
        Store.Place(shops[0], new Placement.Outside("made up"), new PlacedBy.Person(User));

        var undone = await Undo(browser, saved);

        Assert.Contains("Only a part is undone: somebody changed a payment of this answer after it.", undone);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Single(_host.Services.GetRequiredService<RuleStore>().All());
    }

    [Fact]
    public async Task With_no_shop_ticked_nothing_is_saved()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(4, 2);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        var refused = await Post(browser, Page, "Shop", [("id", $"{_food}"), ("choice", $"line:{line}")]);

        Assert.Contains("Tick a shop first. Nothing is saved.", refused);
        Assert.Equal(4, Store.Unplaced().Count);
    }

    [Fact]
    public async Task An_account_with_its_own_statement_and_no_earlier_transfers_says_only_that_its_payments_count()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(2, 1);

        var preview = await Answer(browser, ("lines", $"{line}"));
        var saved = await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        foreach (var page in new[] { preview, saved })
        {
            Assert.Contains("Food account is for Food. Its own payments count, not the transfers to it.", page);
            Assert.DoesNotContain("0 transfers", page);
        }
    }

    [Fact]
    public async Task Undo_of_a_shop_answer_unplaces_its_payments_and_removes_its_rule()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var saved = await Shop(browser, Store.Unplaced()[0].Id, $"line:{household}");

        var undone = await Undo(browser, saved);

        Assert.Contains("Undone: the payments of Made Up Shop aa are not placed again.", undone);
        Assert.Equal(2, Store.Unplaced().Count);
        Assert.Empty(_host.Services.GetRequiredService<RuleStore>().All());
    }

    [Fact]
    public async Task Undo_of_a_shop_answer_is_refused_when_a_payment_changed_after_it()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var first = Store.Unplaced()[0].Id;
        var saved = await Shop(browser, first, $"line:{household}");
        Store.Place(first, new Placement.Outside("made up"), new PlacedBy.Person(User));

        var undone = await Undo(browser, saved);

        Assert.Contains("Not undone: somebody changed a payment of this answer after it. Nothing is changed.", undone);
        Assert.Empty(Store.Unplaced());
        Assert.Single(_host.Services.GetRequiredService<RuleStore>().All());
    }

    [Fact]
    public async Task A_shop_that_is_not_in_the_budget_gets_a_rule_for_later_payments()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));

        var saved = await Shop(browser, Store.Unplaced()[0].Id, "outside");
        Import(Row(Food, 12, 28, -10m, "", "Made Up Shop aa"));

        Assert.Contains("2 payments of Made Up Shop aa are not in the budget.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Equal(0m, Spent(line));
        var rule = Assert.Single(_host.Services.GetRequiredService<RuleStore>().All());
        Assert.Equal(new RuleTarget.Outside("Chosen for this shop"), rule.Target);
    }

    [Fact]
    public async Task An_import_counts_the_payments_that_wait_apart_from_the_questions()
    {
        var browser = await Start();
        var line = Line("Food");
        Store.SetPurpose(_food, new AccountPurpose(_food, [line]), User);
        var csv = string.Join('\n',
            "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
            "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie",
            $"{Food};01-12-2026;EUR;Afschrijvingen;10,00;;Made Up Shop;Betaalautomaat;made up;;;C1",
            $"{Food};02-12-2026;EUR;Afschrijvingen;11,00;;Made Up Shop;Betaalautomaat;made up;;;C2",
            $"{Joint};03-12-2026;EUR;Afschrijvingen;12,00;;Made Up Bakery;Betaalautomaat;made up;;;C3");

        var response = await TemporaryHost.Upload(browser, "/transacties/inlezen", csv);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains("<summary>Questions: 1</summary>", page);
        Assert.Contains("<summary>Waiting for one answer about an own account: 2</summary>", page);
    }

    [Fact]
    public async Task The_question_counts_the_transfers_also_after_the_statement_of_the_account()
    {
        var browser = await Start();
        Line("Food");
        TransferTwelveMonths(500m);
        Import(Row(Food, 1, 1, -10m, "", "Made Up Shop"));

        var asked = await Read(browser, Page);

        Assert.Contains("12 transfers so far.", asked);
    }

    [Fact]
    public async Task An_old_undo_of_all_payments_leaves_a_newer_answer_alone()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var old = await Shops(browser, "all");
        await Answer(browser, ("lines", $"{household}"), ("confirmed", "true"));
        await Shops(browser, "all");

        var undone = await Undo(browser, old);

        Assert.Contains("Not undone: the answer for this account changed after it. Nothing is changed.", undone);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_line_that_is_paid_through_two_accounts_says_per_account_until_when_transfers_count()
    {
        var browser = await Start();
        var line = Line("Food");
        var spare = Store.AddAccount("1000002", "Spare account", AccountKind.Pot, "joint");
        TransferTwelveMonths(500m);
        Import(Row(Food, 7, 1, -450m, "NL00TEST0900000001", "Made Up Shop"));
        Store.SetPurpose(_food, new AccountPurpose(_food, [line]), User);
        Store.SetPurpose(spare, new AccountPurpose(spare, [line]), User);

        var page = await Read(browser, $"/budget/regel/{line}");

        Assert.Contains("Paid through 2 accounts.", page);
        Assert.Contains("<summary>2 accounts</summary>", page);
        Assert.Contains("<bdi>Food account</bdi> <small>transfers count until 1 July 2026, then its own payments</small>", page);
        Assert.Contains("<bdi>Spare account</bdi> <small>transfers count</small>", page);
    }

    [Fact]
    public async Task An_account_saved_for_three_lines_says_the_count_and_has_the_names_in_rows()
    {
        var browser = await Start();
        var lines = new[] { Line("Food"), Line("Household goods"), Line("Pet food") };
        TransferTwelveMonths(500m);

        var saved = await Answer(browser,
            [.. lines.Select(line => ("lines", $"{line}")), ("confirmed", "true")]);

        Assert.Contains("Saved: Food account is for 3 budget lines.", saved);
        Assert.Contains("12 transfers, together € 6.000,00, count on 3 budget lines.", saved);
        Assert.Contains("<summary>3 budget lines</summary>", saved);
        foreach (var name in new[] { "Food", "Household goods", "Pet food" })
            Assert.Contains($"<span class=\"name\"><bdi>{name}</bdi></span>", saved);
        Assert.Empty(ShortMessages.Problems(saved));
    }

    [Fact]
    public async Task An_answer_by_shop_for_an_account_with_three_lines_names_the_chosen_line_only()
    {
        var browser = await Start();
        var lines = new[] { Line("Food"), Line("Household goods"), Line("Pet food") };
        ImportShops(4, 2);
        await Answer(browser, [.. lines.Select(line => ("lines", $"{line}")), ("confirmed", "true")]);

        var saved = await Shop(browser, Store.Unplaced()[0].Id, $"line:{lines[2]}");

        Assert.Contains("2 payments of Made Up Shop aa are on Pet food.", saved);
        Assert.Empty(ShortMessages.Problems(saved));
    }

    [Fact]
    public async Task The_same_lines_again_keep_the_payments_on_the_line()
    {
        var browser = await Start();
        var line = Line("Food");
        ImportShops(2, 1);
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        await Shops(browser, "all");

        var again = await Answer(browser, ("lines", $"{line}"));

        Assert.Contains("Nothing is changed: Food account is already for Food.", again);
        Assert.Empty(Store.Unplaced());
        Assert.Equal(ShopsAnswer.All, Store.Purposes().Single().Shops);
    }

    [Fact]
    public async Task Two_lines_with_the_same_title_are_named_with_their_group_and_a_unique_title_without_one()
    {
        var browser = await Start();
        var food = Line("Food");
        var garden = Budget.AddLine(new NewLine("joint", "Garden", "Food", null, LineKind.Bill,
            new AmountVersion(20m, Rhythm.Monthly, null)), User);
        var pet = Line("Pet food");
        TransferTwelveMonths(500m);

        var two = await Answer(browser, ("lines", $"{food}"), ("lines", $"{garden}"), ("confirmed", "true"));
        var three = await Answer(browser, ("lines", $"{food}"), ("lines", $"{garden}"), ("lines", $"{pet}"), ("confirmed", "true"));

        Assert.Contains("Saved: Food account is for Food (Household) and Food (Garden).", two);
        Assert.Contains("<span class=\"name\"><bdi>Food (Garden)</bdi></span>", three);
        Assert.Contains("<span class=\"name\"><bdi>Pet food</bdi></span>", three);
        Assert.DoesNotContain("Pet food (", three);
    }

    [Fact]
    public async Task Open_of_a_shop_shows_its_open_payments_also_those_with_another_title()
    {
        var browser = await Start();
        var line = Line("Food");
        const string counter = "NL00TEST0900000002";
        Import(
            Row(Food, 1, 2, -10m, counter, "Made Up Grocer"),
            Row(Food, 2, 2, -11m, counter, "Made Up Grocer North"),
            Row(Food, 3, 2, -12m, counter, "Made Up Grocer South"),
            Row(Food, 4, 2, -13m, "", "Made Up Bakery"));
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var answered = Store.Unplaced().Single(row => row.Transaction.CounterName == "Made Up Grocer North").Id;
        Store.Place(answered, new Placement.Outside("made up"), new PlacedBy.Person(User));

        var looked = await Read(browser, $"{Page}?look={_food}");
        var link = Regex.Matches(looked, "<a class=\"open1\" href=\"([^\"]+)\" aria-label=\"Open the payments of Made Up Grocer[^\"]*\"")
            .Single().Groups[1].Value;
        var opened = await Read(browser, link);

        Assert.Contains("You only see the open payments of one shop.", opened);
        Assert.Contains("2 payments", opened);
        Assert.Contains("Made Up Grocer South", opened);
        Assert.DoesNotContain("Made Up Grocer North", opened);
        Assert.DoesNotContain("Made Up Bakery", opened);
        Assert.Contains("name=\"winkel\"", opened);

        foreach (var payment in Store.Unplaced().Where(row => row.Transaction.CounterAccount == counter).ToList())
            Store.Place(payment.Id, new Placement.Outside("made up"), new PlacedBy.Person(User));

        Assert.Contains("The payments of this shop are all answered.", await Read(browser, link));
        Assert.Contains("This shop does not exist.", await Read(browser, "/transacties?winkel=999999"));
    }

    [Fact]
    public async Task The_message_counts_the_shops_that_got_a_rule_when_not_all_of_them_did()
    {
        var browser = await Start();
        var line = Line("Food");
        var household = Line("Household goods");
        ImportShops(2, 1);
        Import(new BankTransaction(Food, $"R{++_references}", new DateOnly(2026, 3, 3), -9m, "", "", "Overboeking", "", null, null));
        await Answer(browser, ("lines", $"{line}"), ("confirmed", "true"));
        var shops = Store.Unplaced().GroupBy(row => row.Transaction.CounterName).Select(shop => shop.First().Id).ToList();

        var saved = await Shop(browser, shops[0], $"line:{household}", ("payment", $"{shops[1]}"));
        Import(Row(Food, 12, 28, -10m, "", "Made Up Shop aa"));
        var rules = await Read(browser, "/transacties/regels");

        Assert.Contains("A rule does the same for later payments of 1 of these 2 shops.", saved);
        Assert.Matches("<span class=\"n\">[0-9]+ payments?</span></summary>", rules);
    }

    private void MoveBack(long line)
    {
        Import(
            Row(Joint, 12, 20, -88m, "NL00TEST0900000001", "Made Up Shop"),
            Row(Joint, 12, 21, 88m, Food, "Food account"));
        var payments = Store.Payments();
        var shop = payments.Single(payment => payment.Transaction.CounterName == "Made Up Shop");
        var back = payments.Single(payment => payment.Transaction.Amount == 88m);
        Assert.NotNull(Store.SayWhatFor(
            new Moved(new StoredTransaction(shop.Id, shop.AccountId, shop.Transaction),
                [(new StoredTransaction(back.Id, back.AccountId, back.Transaction), _food)]),
            new Placement.OnLines([(line, -88m)]), null, User));
    }

    private decimal Spent(long line, int? month = null) => _host.Services.GetRequiredService<LinePayments>().Read()
        .Where(payment => month is null || payment.Transaction.Date.Month == month)
        .SelectMany(payment => payment.Parts)
        .Where(part => part.LineId == line)
        .Sum(part => -part.Amount);

    private List<string> Numbers() => _host.Services.GetRequiredService<LinePayments>().Read()
        .Select(payment => $"{payment.Id} {string.Join(';', payment.Parts)}")
        .ToList();

    private long Line(string name, LineKind kind = LineKind.Bill) => Budget.AddLine(
        new NewLine("joint", "Household", name, null, kind, new AmountVersion(500m, Rhythm.Monthly, null)), User);

    private BankTransaction Row(string account, int month, int day, decimal amount, string counter, string name) => new(
        account, $"R{++_references}", new DateOnly(2026, month, day), amount, counter, name, "Overboeking", "made up", null, null);

    private void Import(params BankTransaction[] rows) => Importer.Import(rows, "knab.csv", User);

    private void TransferTwelveMonths(decimal amount) => Import(Enumerable.Range(1, 12)
        .Select(month => Row(Joint, month, 1, -amount, Food, "Food account"))
        .ToArray());

    private void ImportShops(int payments, int shops) => Import(Enumerable.Range(0, payments)
        .Select(index => Row(Food, 1 + index % 12, 2 + index % 20, -(1m + index % shops), "",
            $"Made Up Shop {(char)('a' + index % shops / 26)}{(char)('a' + index % shops % 26)}"))
        .ToArray());

    private async Task<HttpClient> Start()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _joint = Store.AddAccount(Joint, "Joint account", AccountKind.Joint, "joint");
        _food = Store.AddAccount(Food, "Food account", AccountKind.Pot, "joint");
        return browser;
    }

    private Task<string> Answer(HttpClient browser, params (string Name, string Value)[] fields) =>
        Post(browser, Page, "Purpose", [("id", $"{_food}"), .. fields]);

    private Task<string> Shops(HttpClient browser, string answer) =>
        Post(browser, Page, "Shops", [("id", $"{_food}"), ("answer", answer)]);

    private Task<string> Shop(HttpClient browser, long payment, string choice, params (string Name, string Value)[] fields) =>
        Post(browser, Page, "Shop", [("id", $"{_food}"), ("payment", $"{payment}"), ("choice", choice), .. fields]);

    private Task<string> Undo(HttpClient browser, string saved) =>
        Post(browser, Page, "Undo", [("key", UndoKey().Match(saved).Groups[1].Value)]);

    private static async Task<string> Post(
        HttpClient browser, string page, string handler, (string Name, string Value)[] fields)
    {
        var response = await TemporaryHost.Submit(browser, page, $"{page}?handler={handler}", fields);
        return response.StatusCode == HttpStatusCode.Redirect
            ? await Read(browser, response.Headers.Location!.OriginalString)
            : WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> Read(HttpClient browser, string page)
    {
        var response = await browser.GetAsync(page);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [GeneratedRegex("name=\"key\" value=\"([0-9a-f]+)\"")]
    private static partial Regex UndoKey();
}
