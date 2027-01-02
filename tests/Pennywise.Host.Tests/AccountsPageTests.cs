using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class AccountsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private const string Page = "/transacties/rekeningen";
    private const string Household = "NL00TEST0123456789";
    private const string Savings = "1000001";
    private const string Other = "1000002";
    private const string Question = "Does the money for bills wait on the joint account?";
    private const string OnePlace = "The money for bills is on the account that pays them.";

    private readonly TemporaryHost _host = new();

    public AccountsPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private Account Stored(long id) => Store.Accounts().Single(account => account.Id == id);

    [Fact]
    public async Task A_change_of_kind_to_bills_moves_the_pot_and_the_one_before_is_a_savings_account_again()
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("joint", "Home", "Water", null, LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null)), User);
        var old = Store.AddAccount(Household, "Old bills", AccountKind.Bills, "joint");
        var savings = Store.AddAccount(Savings, "Rainy day", AccountKind.Pot, "joint");

        var saved = await Send(browser, "Change", ("id", $"{savings}"), ("Name", "New bills"), ("Kind", "Bills"),
            ("Owner", "joint"));

        Assert.Contains("Saved: New bills.", saved);
        Assert.Contains("New bills is now used for this, not Old bills.", saved);
        Assert.Equal((AccountKind.Bills, "New bills", Savings), (Stored(savings).Kind, Stored(savings).Name, Stored(savings).Number));
        Assert.Equal(AccountKind.Pot, Stored(old).Kind);
        Assert.Equal(savings, Balances.BillsAccount);
        Assert.Contains("<h1>New bills</h1>", await Read(await browser.GetAsync("/")));
    }

    [Fact]
    public async Task The_stored_bills_account_is_chosen_in_the_list_and_stays_when_the_buffer_is_saved()
    {
        var browser = await SignedIn();
        Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        var joint = Store.AddAccount(Savings, "Samen", AccountKind.Joint, "joint");
        Store.ChooseBillsAccount(joint);

        var page = await Read(await browser.GetAsync(Page));
        await Send(browser, "Buffer", ("seen", "0"), ("buffer", "300"));

        Assert.Contains($"<option value=\"{joint}\" selected=\"selected\">", page);
        Assert.Contains(OnePlace, page);
        Assert.Contains("Joint account · money for bills", page);
        Assert.Equal((300m, joint), (Balances.Buffer, Balances.BillsAccount));
    }

    [Fact]
    public async Task A_joint_account_as_bills_account_is_asked_about_first()
    {
        var browser = await SignedIn();
        var bills = Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        var joint = Store.AddAccount(Savings, "Samen", AccountKind.Joint, "joint");

        var asked = await Send(browser, "Bills", ("bills", $"{joint}"));

        Assert.Contains(Question, asked);
        Assert.Equal(bills, Balances.BillsAccount);

        var saved = await Send(browser, "Bills", ("bills", $"{joint}"), ("confirmed", "true"));

        Assert.Contains("Saved: the money for bills waits on Samen.", saved);
        Assert.Equal(joint, Balances.BillsAccount);
        Assert.Equal((AccountKind.Joint, AccountKind.Pot), (Stored(joint).Kind, Stored(bills).Kind));
    }

    [Fact]
    public async Task An_account_that_was_not_ticked_is_found_and_added_and_its_payments_are_transfers()
    {
        var browser = await SignedIn();
        Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        Import(("T1", Savings, "Bank costs"), ("T2", Savings, "Bank costs"), ("T3", Other, "Shop"));
        Store.ConfirmOwnAccounts([], [Savings], User);

        var page = await Read(await browser.GetAsync(Page));

        Assert.Contains("Not my accounts", page);
        Assert.Contains("Voorbeeld", page);
        Assert.Contains("<span>2 payments, <span class=\"n\">€ 20,00</span></span>", page);
        Assert.Contains("Bank costs", page);
        Assert.Contains("It is mine after all", page);
        Assert.Contains("value=\"Bank costs\"", page);

        var saved = await Send(browser, null, ("other", "true"), ("Number", Savings), ("Name", "Bank costs"),
            ("Kind", "Pot"), ("Owner", "joint"));

        Assert.Contains("Saved: Bank costs. 2 payments placed as transfer.", saved);
        Assert.DoesNotContain("Not my accounts", saved);
        Assert.Equal(["T3"], Store.Unplaced().Select(row => row.Transaction.Reference));
        Assert.Empty(Store.NotOwnAccounts());
    }

    [Fact]
    public async Task An_account_that_is_not_mine_after_all_goes_away_after_the_question_and_its_transfers_are_questions()
    {
        var browser = await SignedIn();
        Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");
        Import([.. Enumerable.Range(1, 12).Select(row => ($"T{row}", Savings, "Opzij"))]);
        _host.Services.GetRequiredService<Importer>().PlaceUnplaced();
        Assert.Empty(Store.Unplaced());

        var asked = await Read(await browser.GetAsync($"{Page}?remove={savings}"));

        Assert.Contains("Remove Sparen? 12 payments to and from it become questions again.", asked);
        Assert.Equal(2, Store.Accounts().Count);

        var saved = await Send(browser, "Remove", ("id", $"{savings}"));

        Assert.Contains("Removed: Sparen. 12 payments are questions again.", saved);
        Assert.Equal(12, Store.Unplaced().Count);
        Assert.Single(Store.Accounts());
        Assert.Equal([Savings], Store.NotOwnAccounts());
        Assert.Contains("It is mine after all", saved);
    }

    [Fact]
    public async Task An_account_with_an_imported_statement_cannot_be_removed()
    {
        var browser = await SignedIn();
        var bills = Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        Import(("T1", Savings, "Opzij"));

        var page = await Read(await browser.GetAsync($"{Page}?remove={bills}"));
        var refused = await Send(browser, "Remove", ("id", $"{bills}"));

        Assert.Contains("Its own statement was imported, so it cannot be removed.", page);
        Assert.DoesNotContain("Yes, remove it", page);
        Assert.Contains("This account cannot be removed. Nothing is saved.", refused);
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task A_change_without_a_name_is_refused_in_its_row_and_nothing_is_saved()
    {
        var browser = await SignedIn();
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");

        var page = await Read(await TemporaryHost.Submit(browser, Page, $"{Page}?handler=Change",
            ("id", $"{savings}"), ("Name", " "), ("Kind", "Joint"), ("Owner", "joint")));

        Assert.Contains($"Give account {Savings} a name.", page);
        Assert.Contains($"id=\"account-{savings}\" open=\"open\"", page);
        Assert.Contains($"<button form=\"change-{savings}\">Save</button>", page);
        Assert.Equal(("Sparen", AccountKind.Pot), (Stored(savings).Name, Stored(savings).Kind));
    }

    [Fact]
    public async Task The_owner_of_an_account_is_changed_to_another_person()
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("Noor", "Fun", "Sport", null, LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null)), User);
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");

        var saved = await Send(browser, "Change", ("id", $"{savings}"), ("Name", "Sparen"), ("Kind", "Pot"),
            ("Owner", "Noor"));

        Assert.Contains("Saved: Sparen.", saved);
        Assert.Equal("Noor", Stored(savings).Owner);
    }

    [Fact]
    public async Task A_bills_account_that_becomes_a_savings_account_leaves_no_bills_account()
    {
        var browser = await SignedIn();
        var bills = Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");

        var saved = await Send(browser, "Change", ("id", $"{bills}"), ("Name", "Vast"), ("Kind", "Pot"),
            ("Owner", "joint"));

        Assert.Contains("Pennywise does not know now where the money for bills waits. Choose an account under Own accounts.", saved);
        Assert.Null(Balances.BillsAccount);
        Assert.Equal(AccountKind.Pot, Stored(bills).Kind);
    }

    [Fact]
    public async Task With_a_joint_account_chosen_beside_a_bills_account_the_page_asks_which_one_it_is()
    {
        var browser = await SignedIn();
        var (joint, bills) = JointChosenBesideABillsAccount();

        var page = await Read(await browser.GetAsync(Page));

        Assert.Contains("<strong>Is it Vast?</strong> Samen is chosen, and Vast has the kind Savings for bills.", page);
        Assert.Equal(joint, Balances.BillsAccount);

        var saved = await Send(browser, "Bills", ("bills", $"{joint}"));

        Assert.DoesNotContain("Is it Vast?", saved);
        Assert.Equal((joint, AccountKind.Pot), (Balances.BillsAccount, Stored(bills).Kind));
    }

    [Theory]
    [InlineData("Bills")]
    [InlineData("Joint")]
    public async Task Saving_only_a_new_name_never_moves_the_choice_of_the_bills_account(string renamed)
    {
        var browser = await SignedIn();
        var (joint, bills) = JointChosenBesideABillsAccount();

        var saved = await Send(browser, "Change", ("id", $"{(renamed == "Bills" ? bills : joint)}"), ("Name", "New name"),
            ("Kind", renamed), ("Owner", "joint"));

        Assert.Contains("Saved: New name.", saved);
        Assert.DoesNotContain("is now used for this", saved);
        Assert.Equal((joint, AccountKind.Bills, AccountKind.Joint), (Balances.BillsAccount, Stored(bills).Kind, Stored(joint).Kind));
    }

    [Fact]
    public async Task After_a_removal_the_rules_place_their_payments_again_and_the_rest_are_questions()
    {
        var browser = await SignedIn();
        Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");
        var budget = _host.Services.GetRequiredService<BudgetStore>();
        budget.AddLine(
            new NewLine("joint", "Home", "Water", null, LineKind.Bill, new AmountVersion(10m, Rhythm.Monthly, null)), User);
        var line = budget.Lines().Single().Id;
        Import(("T1", Savings, "Water"), ("T2", Savings, "Opzij"), ("T3", Savings, "Water"), ("T4", Savings, "Opzij"),
            ("T5", Savings, "Opzij"));
        _host.Services.GetRequiredService<Importer>().PlaceUnplaced();
        _host.Services.GetRequiredService<RuleStore>()
            .Add(new Rule(0, Savings, null, null, "Water", null, new RuleTarget.Lines([line])), User);

        var saved = await Send(browser, "Remove", ("id", $"{savings}"));

        Assert.Contains("<p>Removed: Sparen. 3 payments are questions again.</p>", saved);
        Assert.Contains("<p>2 payments are on Water, placed by your rules.</p>", saved);
        Assert.Equal(["T2", "T4", "T5"], Store.Unplaced().Select(row => row.Transaction.Reference).Order());
        Assert.Equal(
            ["T1", "T3"],
            Store.Payments().Where(payment => payment.Parts.Any(part => part.LineId == line))
                .Select(payment => payment.Transaction.Reference).Order());
    }

    [Fact]
    public async Task The_question_before_removing_says_that_a_payment_with_more_parts_is_asked_again_as_a_whole()
    {
        var browser = await SignedIn();
        Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");
        Import(("T1", Savings, "Opzij"), ("T2", Savings, "Opzij"));
        _host.Services.GetRequiredService<Importer>().PlaceUnplaced();

        var whole = await Read(await browser.GetAsync($"{Page}?remove={savings}"));
        Execute("INSERT INTO allocation(transaction_id, cents, outside_reason, placed_by_user) " +
            "SELECT transaction_id, 0, 'Gift', 'aad:test:sam' FROM allocation LIMIT 1");
        var split = await Read(await browser.GetAsync($"{Page}?remove={savings}"));

        Assert.DoesNotContain("more parts", whole);
        Assert.Contains("1 payment of them has more parts. The whole payment becomes a question again, with all its parts.", split);
    }

    [Fact]
    public async Task An_unknown_account_is_refused_as_bills_account()
    {
        var browser = await SignedIn();
        var bills = Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");

        var page = await Send(browser, "Bills", ("bills", $"{bills + 98}"));

        Assert.Contains("Choose an account from the list. Nothing is saved.", page);
        Assert.Equal(bills, Balances.BillsAccount);
    }

    [Fact]
    public async Task An_owner_that_is_not_in_the_list_is_not_replaced_by_another_one()
    {
        var browser = await SignedIn();
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "Noor");

        var page = await Read(await browser.GetAsync(Page));
        var refused = await Send(browser, "Change", ("id", $"{savings}"), ("Name", "New name"), ("Kind", "Pot"),
            ("Owner", ""));

        Assert.Matches("<select name=\"Owner\" required>\\s*<option value=\"\">Choose whose account</option>", page);
        Assert.Contains($"Choose whose account {Savings} is.", refused);
        Assert.Equal(("Sparen", "Noor"), (Stored(savings).Name, Stored(savings).Owner));
    }

    [Fact]
    public async Task An_account_with_a_typed_balance_cannot_be_removed()
    {
        var browser = await SignedIn();
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");
        Balances.Add(new Balance(savings, new DateOnly(2026, 12, 1), 100m, User));

        var page = await Read(await browser.GetAsync($"{Page}?remove={savings}"));
        var refused = await Send(browser, "Remove", ("id", $"{savings}"));

        Assert.Contains("A balance was typed for it, so it cannot be removed.", page);
        Assert.DoesNotContain("Yes, remove it", page);
        Assert.Contains("This account cannot be removed. Nothing is saved.", refused);
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task An_account_to_which_extra_was_moved_cannot_be_removed()
    {
        var browser = await SignedIn();
        var bills = Store.AddAccount(Household, "Vast", AccountKind.Bills, "joint");
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");
        var line = _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine("joint", "Home", "Repairs", null,
            LineKind.Reserve, new AmountVersion(120m, Rhythm.Yearly, null)), User);
        _host.Services.GetRequiredService<ExtraStore>()
            .Add([new NewExtraMove(line, null, bills, savings, 30m)], new DateOnly(2026, 12, 1), User, "", 0);

        var page = await Read(await browser.GetAsync($"{Page}?remove={savings}"));
        var refused = await Send(browser, "Remove", ("id", $"{savings}"));

        Assert.Contains("Extra of a budget line was moved from or to it, so it cannot be removed.", page);
        Assert.DoesNotContain("Yes, remove it", page);
        Assert.Contains("This account cannot be removed. Nothing is saved.", refused);
        Assert.Equal(2, Store.Accounts().Count);
    }

    [Fact]
    public async Task The_bills_account_is_removed_after_the_question_and_there_is_none_then()
    {
        var browser = await SignedIn();
        var joint = Store.AddAccount(Savings, "Samen", AccountKind.Joint, "joint");
        Store.ChooseBillsAccount(joint);

        var asked = await Read(await browser.GetAsync($"{Page}?remove={joint}"));
        var saved = await Send(browser, "Remove", ("id", $"{joint}"));

        Assert.Contains("The money for bills waits on it. Pennywise then does not know where that money waits.", asked);
        Assert.Contains("Pennywise does not know now where the money for bills waits. Choose an account under Own accounts.", saved);
        Assert.Null(Balances.BillsAccount);
        Assert.Empty(Store.Accounts());
    }

    [Fact]
    public async Task The_question_and_the_message_say_that_the_rules_to_the_account_are_removed()
    {
        var browser = await SignedIn();
        var savings = Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        rules.Add(new Rule(0, Other, null, null, null, false, new RuleTarget.Transfer(savings)), User);

        var asked = await Read(await browser.GetAsync($"{Page}?remove={savings}"));
        var saved = await Send(browser, "Remove", ("id", $"{savings}"));

        Assert.Contains(
            "1 rule of yours that points to it is removed too. Adding the account again does not bring it back.", asked);
        Assert.Contains("1 rule to it removed too.", saved);
        Assert.Empty(rules.All());
    }

    [Fact]
    public async Task It_is_mine_after_all_for_a_known_number_shows_no_button_for_a_form_that_is_gone()
    {
        var browser = await SignedIn();
        Store.AddAccount(Savings, "Sparen", AccountKind.Pot, "joint");

        var page = await Send(browser, null, ("other", "true"), ("Number", Savings), ("Name", "Sparen"),
            ("Kind", "Pot"), ("Owner", "joint"));

        Assert.Contains("This account number is already known. Nothing is saved.", page);
        Assert.DoesNotContain($"form=\"other-{Savings}\"", page);
    }

    [Fact]
    public async Task The_start_page_says_that_it_needs_a_bills_account_until_one_is_chosen()
    {
        var browser = await SignedIn();
        var account = Store.AddAccount(Household, "Lasten", AccountKind.Joint, "joint");

        var before = await Read(await browser.GetAsync("/"));
        await Send(browser, "Bills", ("bills", $"{account}"), ("confirmed", "true"));
        var after = await Read(await browser.GetAsync("/"));

        Assert.Contains($"<a class=\"button plain\" href=\"{Page}\">Choose the account</a>", before);
        Assert.DoesNotContain("Choose the account", after);
        Assert.Equal(account, Balances.BillsAccount);
    }

    [Fact]
    public async Task A_name_with_HTML_is_shown_as_text()
    {
        var browser = await SignedIn();
        Store.AddAccount(Savings, "<b>Pot</b>", AccountKind.Pot, "joint");

        var page = await (await browser.GetAsync(Page)).Content.ReadAsStringAsync();

        Assert.DoesNotContain("<b>Pot</b>", page);
        Assert.Contains("&lt;b&gt;Pot&lt;/b&gt;", page);
    }

    [Fact]
    public async Task A_chosen_savings_account_is_named_with_what_must_stay_in_it()
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("joint", "Home", "Water", null, LineKind.Bill,
                new AmountVersion(240m, Rhythm.Yearly, null)), User);
        Store.AddAccount(Household, "Samen", AccountKind.Joint, "joint");
        var savings = Store.AddAccount(Savings, "Bills savings", AccountKind.Pot, "joint");

        var before = await Read(await browser.GetAsync("/"));
        await Send(browser, "Bills", ("bills", $"{savings}"));
        var after = await Read(await browser.GetAsync("/"));
        var accounts = await Read(await browser.GetAsync(Page));

        Assert.Contains("Where does the money for your yearly bills wait?", before);
        Assert.Contains("<h1>Bills savings</h1>", after);
        Assert.Contains("Must stay in this account: <strong>€ 490,00</strong>", after);
        Assert.Contains("<label>Always stays here", accounts);
        Assert.Contains("<h2>Where does the money for bills wait?</h2>", accounts);
        Assert.DoesNotContain(OnePlace, accounts);
    }

    private (long Joint, long Bills) JointChosenBesideABillsAccount()
    {
        var joint = Store.AddAccount(Household, "Samen", AccountKind.Joint, "joint");
        var bills = Store.AddAccount(Savings, "Vast", AccountKind.Pot, "joint");
        Store.ChooseBillsAccount(joint);
        Execute($"UPDATE account SET kind = 'Bills' WHERE id = {bills}");
        return (joint, bills);
    }

    private void Execute(string sql)
    {
        using var connection = _host.Services.GetRequiredService<Database>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private void Import(params (string Reference, string Counter, string Description)[] rows) => Store.Import(
        [.. rows.Select(row => new BankTransaction(Household, row.Reference, new DateOnly(2026, 12, 1), -10m,
            row.Counter, "Voorbeeld", "Overboeking", row.Description, null, null))],
        "knab.csv", User);

    private static async Task<string> Send(HttpClient browser, string? handler, params (string Name, string Value)[] fields)
    {
        var response = await TemporaryHost.Submit(
            browser, Page, handler is null ? Page : $"{Page}?handler={handler}", fields);
        return response.StatusCode == HttpStatusCode.Redirect
            ? await Read(await browser.GetAsync(response.Headers.Location))
            : await Read(response);
    }

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
