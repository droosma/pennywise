using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class IngCardImportTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/inlezen";
    private const string Questions = "/transacties/vragen";
    private const string Joint = "NL00TEST0000000011";
    private const string CardNumber = "000000000000";
    private const string Personal = "NL00TEST0000000022";
    private const string Masked = "1234 **** **** 5678";
    private const string Pot = "NL00TEST0000000033";
    private const string OwnAccounts = "/transacties/rekeningen";
    private const string User = "aad:test:sam";

    private const string CardHeader =
        "\"Date\";\"Name / Description\";\"Transaction type\";\"Debit/credit\";\"Amount (EUR)\";\"Notifications\";\"Card number\"";

    private const string AccountHeader =
        "\"Date\";\"Name / Description\";\"Account\";\"Counterparty\";\"Code\";\"Debit/credit\";\"Amount (EUR)\";" +
        "\"Transaction type\";\"Notifications\"";

    private readonly TemporaryHost _host = new();

    public IngCardImportTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private static string Line(params string[] fields) => string.Join(';', fields.Select(field => $"\"{field}\""));

    private static string Bought(string date, string name, string amount) =>
        Line(date, name, "Payment", "Debit", amount, "", Masked);

    private static string Refunded(string date, string name, string amount) =>
        Line(date, name, "Payment", "Credit", amount, "", Masked);

    private static string Repaid(string date, string amount) => Line(date, "AFLOSSING", "Repayment", "Credit", amount, "", "");

    private static string Paid(string date, string amount, string name = "Move to card", string counter = CardNumber) =>
        Line(date, name, Joint, counter, "GT", "Debit", amount, "Online Banking", "");

    private static string CardFile(params string[] rows) => string.Join("\n", rows.Prepend(CardHeader));

    private static string AccountFile(params string[] rows) => string.Join("\n", rows.Prepend(AccountHeader));

    private long Card() => Store.Accounts().Single(account => account.Kind == AccountKind.CreditCard).Id;

    private long AddLine(string name) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Household", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Monthly, null)), User);

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        return browser;
    }

    private static async Task<string> Upload(HttpClient browser, string file, string name = "card.csv",
        params (string, string)[] fields) =>
        WebUtility.HtmlDecode(await (await TemporaryHost.UploadFiles(browser, Page, [(name, file)], fields))
            .Content.ReadAsStringAsync());

    private static (string, string)[] NewCard(string number = CardNumber, string key = "1234********5678") =>
    [
        ("cards[0].Key", key), ("cards[0].Account", CardForm.New), ("cards[0].Name", "Card"),
        ("cards[0].Owner", "joint"), ("cards[0].Number", number),
    ];

    private void AssertTransfersBothSides(int repayments)
    {
        var joint = Store.Accounts().Single(account => account.Kind == AccountKind.Joint).Id;
        var card = Card();
        var transfers = Store.Payments().Where(payment => payment.Parts is [{ OtherAccountId: not null }]).ToList();
        Assert.Equal(repayments, transfers.Count(payment => payment.AccountId == joint && payment.Parts[0].OtherAccountId == card));
        Assert.Equal(repayments, transfers.Count(payment => payment.AccountId == card && payment.Parts[0].OtherAccountId == joint));
        Assert.All(transfers, payment => Assert.Null(payment.Parts[0].LineId));
    }

    [Fact]
    public async Task A_purchase_is_a_question_and_its_repayment_a_transfer_on_both_sides()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Repaid("2026-12-02", "64.95"), Bought("2026-12-01", "Voorbeeld Sport", "64.95")),
            fields: NewCard());
        await Upload(browser, AccountFile(Paid("20261203", "64,95")), "account.csv");

        AssertTransfersBothSides(1);
        Assert.Empty(Assert.Single(Store.Unplaced()).Transaction.CounterAccount);
        Assert.Equal("Voorbeeld Sport", Assert.Single(Store.Unplaced()).Transaction.CounterName);
        var questions = await browser.GetStringAsync(Questions);
        Assert.Contains("Voorbeeld Sport", questions);
        Assert.Contains("1 question left", questions);
        Assert.DoesNotContain("Belong together", questions);
    }

    [Fact]
    public async Task Three_purchases_and_one_monthly_repayment_of_their_sum_are_the_same()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00"), Bought("2026-12-03", "Third", "30.00"),
            Bought("2026-12-02", "Second", "20.00"), Bought("2026-12-01", "First", "10.00")), fields: NewCard(""));
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Incasso ING creditcard", "")), "account.csv");

        AssertTransfersBothSides(1);
        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Theory]
    [InlineData(true, "nothing", false)]
    [InlineData(false, "nothing", false)]
    [InlineData(true, "rule", false)]
    [InlineData(false, "rule", false)]
    [InlineData(true, "purpose", false)]
    [InlineData(false, "purpose", false)]
    [InlineData(true, "purpose", true)]
    [InlineData(false, "purpose", true)]
    public async Task The_order_of_the_two_files_gives_the_same_result(bool accountFirst, string placedBy, bool named)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var from = Store.Accounts().Single(one => one.Kind == AccountKind.Joint).Id;
        var number = Joint;
        if (placedBy == "rule")
        {
            _host.Services.GetRequiredService<RuleStore>().Add(
                new Rule(0, null, null, null, "Move", false, new RuleTarget.Lines([line])), User);
        }
        else if (placedBy == "purpose")
        {
            number = "NL00TEST0000000022";
            from = Store.AddAccount(number, "Personal", AccountKind.Personal, "joint");
            Store.SetPurpose(from, new AccountPurpose(from, [line], ShopsAnswer.All), User);
        }

        var card = CardFile(Repaid("2026-12-02", "64.95"), Bought("2026-12-01", "Voorbeeld Sport", "64.95"));
        var account = AccountFile(Paid("20261203", "64,95", "Move", named ? CardNumber : "")).Replace(Joint, number);
        if (accountFirst)
        {
            await Upload(browser, account, "account.csv");
            await Upload(browser, card, fields: NewCard());
        }
        else
        {
            await Upload(browser, card, fields: NewCard());
            await Upload(browser, account, "account.csv");
        }

        if (placedBy != "nothing" && !named)
        {
            var repayment = Assert.Single(Store.Unplaced(), row => IngCardCsv.IsRepayment(row.Transaction));
            Assert.Equal(line, Assert.Single(Store.Payments().SelectMany(payment => payment.Parts)).LineId);
            await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{repayment.Id}"), ("Pick", $"repaid:{from}"));
        }

        var payments = Store.Payments().Where(payment => payment.Parts is [{ OtherAccountId: not null }]).ToList();
        Assert.Equal(new[] { from, Card() }.Order(), payments.Select(payment => payment.Parts[0].OtherAccountId!.Value).Order());
        Assert.Equal("Voorbeeld Sport", Assert.Single(Store.Unplaced()).Transaction.CounterName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_the_rule_of_the_account_side_pairs_it_only_when_it_goes_back_to_the_questions(bool back)
    {
        const string rulesPage = "/transacties/regels";
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var rule = _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, null, null, null, "Move", false, new RuleTarget.Lines([line])), User);
        await Upload(browser, CardFile(Repaid("2026-12-02", "64.95")), fields: NewCard(key: ""));
        await Upload(browser, AccountFile(Paid("20261203", "64,95", "Move", "")), "account.csv");
        var repayment = Assert.Single(Store.Unplaced()).Id;

        var removed = await TemporaryHost.Submit(browser, rulesPage, rulesPage, ("id", $"{rule}"), ("back", $"{back}"));

        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        if (back)
        {
            AssertTransfersBothSides(1);
            return;
        }

        Assert.Equal(repayment, Assert.Single(Store.Unplaced()).Id);
        Assert.Equal(line, Assert.Single(Store.Payments().SelectMany(payment => payment.Parts)).LineId);
    }

    [Fact]
    public async Task A_payment_that_was_corrected_after_the_pairing_stays_on_its_line()
    {
        var browser = await SignedIn();
        var line = AddLine("Card fee");
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));
        await Upload(browser, AccountFile(Paid("20261221", "60,00")), "account.csv");
        var joint = Store.Accounts().Single(account => account.Kind == AccountKind.Joint).Id;
        var paid = Store.Payments().Single(payment => payment.AccountId == joint);
        Store.Place(paid.Id, new Placement.OnLines([(line, paid.Transaction.Amount)]), new PlacedBy.Person(User));

        _host.Services.GetRequiredService<Importer>().PlaceUnplaced();

        Assert.Equal(line, Assert.Single(Store.Payments().Single(payment => payment.Id == paid.Id).Parts).LineId);
    }

    [Fact]
    public async Task Only_the_file_with_cards_of_two_accounts_is_refused()
    {
        var browser = await SignedIn();
        var one = Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");
        var two = Store.AddAccount("111111111111", "Other card", AccountKind.CreditCard, "joint");
        Store.KeepCardNumbers(one, ["1234********5678"]);
        Store.KeepCardNumbers(two, ["1234********9999"]);
        var own = CardFile(Bought("2026-12-01", "Voorbeeld", "5.00"));
        var mixed = CardFile(Bought("2026-12-02", "Voorbeeld", "6.00"),
            Bought("2026-12-03", "Voorbeeld", "7.00").Replace("5678", "9999"));

        var page = WebUtility.HtmlDecode(await (await TemporaryHost.UploadFiles(
            browser, Page, [("own.csv", own), ("mixed.csv", mixed)], [])).Content.ReadAsStringAsync());

        Assert.Equal(2, page.Split("The cards in this file belong to two accounts").Length);
        Assert.Equal(-5m, Assert.Single(Store.Payments()).Transaction.Amount);
    }

    [Fact]
    public async Task A_removed_card_account_is_forgotten_and_its_card_is_asked_again()
    {
        var browser = await SignedIn();
        var card = Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");
        Store.KeepCardNumbers(card, ["1234********5678"]);
        const string accounts = "/transacties/rekeningen";

        var removed = await TemporaryHost.Submit(browser, accounts, $"{accounts}?handler=Remove", ("id", $"{card}"));

        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Single(Store.Accounts());
        Assert.Contains("Which card is this?", await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld", "5.00"))));
    }

    [Fact]
    public async Task A_credit_card_cannot_hold_the_money_for_bills()
    {
        var browser = await SignedIn();
        var card = Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");
        const string accounts = "/transacties/rekeningen";

        var refused = await TemporaryHost.Submit(browser, accounts, $"{accounts}?handler=Bills",
            ("bills", $"{card}"), ("confirmed", "true"));

        Assert.Contains("Choose an account from the list. Nothing is saved.",
            WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Null(_host.Services.GetRequiredService<BalanceStore>().BillsAccount);
    }

    [Fact]
    public async Task With_the_number_of_the_card_the_account_side_is_a_transfer_before_the_file_of_the_card()
    {
        var browser = await SignedIn();
        Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");

        await Upload(browser, AccountFile(Paid("20261203", "64,95")), "account.csv");

        Assert.Equal(Card(), Assert.Single(Assert.Single(Store.Payments()).Parts).OtherAccountId);
    }

    [Fact]
    public async Task A_repayment_that_a_rule_put_on_a_line_becomes_a_transfer_and_the_page_says_so()
    {
        var browser = await SignedIn();
        var line = AddLine("Card bill");
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, null, null, null, "Incasso", false, new RuleTarget.Lines([line])), User);
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Incasso ING creditcard", "")), "account.csv");

        var page = await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));

        Assert.True(page.Contains("1 payment of before is now a repayment of the card"), page[page.IndexOf("<main", StringComparison.Ordinal)..]);
        AssertTransfersBothSides(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_named_payment_that_a_rule_placed_is_a_transfer_without_a_repayment_in_both_orders(bool accountFirst)
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<RuleStore>().Add(new Rule(
            0, null, null, null, "Incasso", false, new RuleTarget.Lines([AddLine("Card bill")])), User);
        var account = AccountFile(Paid("20261221", "60,00", "Incasso ING creditcard", ""));
        var card = CardFile(Bought("2026-12-01", "Voorbeeld", "60.00"));

        if (accountFirst)
            await Upload(browser, account, "account.csv");
        await Upload(browser, card, fields: NewCard());
        if (!accountFirst)
            await Upload(browser, account, "account.csv");

        var joint = Store.Accounts().Single(one => one.Kind == AccountKind.Joint).Id;
        var part = Assert.Single(Store.Payments().Single(payment => payment.AccountId == joint).Parts);
        Assert.Equal(Card(), part.OtherAccountId);
        Assert.Null(part.LineId);
    }

    [Fact]
    public async Task A_named_payment_that_a_person_placed_is_warned_about_while_the_card_file_has_no_repayment()
    {
        var browser = await SignedIn();
        var line = AddLine("Card bill");
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Incasso ING creditcard", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        Store.Place(paid.Id, new Placement.OnLines([(line, paid.Transaction.Amount)]), new PlacedBy.Person(User));

        var page = await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld", "60.00")), fields: NewCard());

        Assert.Contains("What was bought with the card may count twice", page);
        Assert.Contains($"/transacties/anders/{paid.Id}", page);
        Assert.Equal(line, Assert.Single(Store.Payments().Single(payment => payment.Id == paid.Id).Parts).LineId);
    }

    [Fact]
    public async Task The_answer_makes_a_payment_of_a_person_a_transfer_and_undo_puts_it_back_on_its_line()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Move", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        Store.Place(paid.Id, new Placement.OnLines([(line, paid.Transaction.Amount)]), new PlacedBy.Person(User));
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Unplaced()).Id;

        var answered = await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{repayment}"), ("Pick", $"repaid:{paid.AccountId}"));

        var saved = answered.Headers.Location!.ToString();
        var page = WebUtility.HtmlDecode(await browser.GetStringAsync(saved));
        Assert.Contains("Also a transfer now, on no budget line: 1 payment of that account.", page);
        AssertTransfersBothSides(1);

        var key = System.Text.RegularExpressions.Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        var undone = await TemporaryHost.Submit(browser, saved, $"{Questions}?handler=Undo", ("key", key));

        Assert.Equal(HttpStatusCode.Redirect, undone.StatusCode);
        Assert.Equal(repayment, Assert.Single(Store.Unplaced()).Id);
        Assert.Equal(line, Assert.Single(Store.Payments().Single(payment => payment.Id == paid.Id).Parts).LineId);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_repayment_changed_on_its_own_page_counts_once_and_undo_puts_both_payments_back(
        bool fromCard, bool ruled)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        if (ruled)
        {
            _host.Services.GetRequiredService<RuleStore>().Add(
                new Rule(0, null, null, null, "Move", false, new RuleTarget.Lines([line])), User);
        }

        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Move", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        if (!ruled)
            Store.Place(paid.Id, new Placement.OnLines([(line, paid.Transaction.Amount)]), new PlacedBy.Person(User));
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Unplaced()).Id;
        if (fromCard)
            Store.Place(repayment, new Placement.OnLines([(line, 60m)]), new PlacedBy.Person(User));
        var before = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);
        Assert.Equal(ruled, Assert.Single(before[paid.Id]).RuleId is not null);

        var url = $"/transacties/anders/{(fromCard ? repayment : paid.Id)}";
        var seen = Found(await browser.GetStringAsync(url), "name=\"seen\" value=\"([^\"]*)\"");
        (string, string)[] answer = fromCard
            ? [("Pick", $"repaid:{paid.AccountId}")]
            : [("Other", Pages.Transactions.Answer.Transfer), ("Account", $"{Card()}")];
        var answered = await TemporaryHost.Submit(browser, url, url, [.. answer, ("seen", seen)]);
        var saved = answered.Headers.Location!.ToString();
        var page = WebUtility.HtmlDecode(await browser.GetStringAsync(saved));
        var now = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);
        Assert.DoesNotContain(now.Values.SelectMany(parts => parts), part => part.LineId is not null);
        Assert.Equal(Card(), Assert.Single(now[paid.Id]).OtherAccountId);
        if (fromCard)
        {
            Assert.Contains("Also a transfer now, on no budget line: 1 payment of that account.", page);
            AssertTransfersBothSides(1);
        }
        else
        {
            Assert.Contains("Also a transfer now, on no budget line: 1 repayment of the card.", page);
            AssertTransfersBothSides(1);
        }

        var undone = await TemporaryHost.Submit(browser, saved, Found(page, "action=\"([^\"]*handler=Undo[^\"]*)\""));

        Assert.Contains("Undone: the payment is placed as before.",
            WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString())));
        var after = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);
        Assert.All(before, payment => Assert.Equal(payment.Value, after[payment.Key]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_account_for_a_repayment_releases_the_earlier_partner_and_undo_takes_it_again(bool ruled)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var personal = Store.AddAccount(Personal, "Personal", AccountKind.Personal, "joint");
        var joint = Store.Accounts().Single(account => account.Kind == AccountKind.Joint).Id;
        if (ruled)
        {
            _host.Services.GetRequiredService<RuleStore>().Add(
                new Rule(0, null, null, null, "Move", false, new RuleTarget.Lines([line])), User);
        }

        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "")), "account.csv");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Payments(), payment => payment.AccountId == Card()).Id;
        if (ruled)
            await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{repayment}"), ("Pick", $"repaid:{joint}"));
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Other", "").Replace(Joint, Personal)), "personal.csv");
        var first = Assert.Single(Store.Payments(), payment => payment.AccountId == joint).Id;
        var second = Assert.Single(Store.Payments(), payment => payment.AccountId == personal).Id;
        AssertRepaidBy(repayment, first, second);
        var before = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);

        var (saved, page) = await Change(browser, repayment, ("Pick", $"repaid:{personal}"));

        AssertRepaidBy(repayment, second, first);
        Assert.Contains("Also a transfer now, on no budget line: 1 payment of that account; 1 other " +
            (ruled ? "is placed by a rule again." : "is a question again."), page);
        var released = Store.Payments().Single(payment => payment.Id == first);
        Assert.Equal(ruled ? [line] : [], released.Parts.Select(part => part.LineId!.Value));

        await TemporaryHost.Submit(browser, saved, Found(page, "action=\"([^\"]*handler=Undo[^\"]*)\""));

        AssertRepaidBy(repayment, first, second);
        var after = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);
        Assert.All(before, payment => Assert.Equal(payment.Value, after[payment.Key]));
    }

    [Fact]
    public async Task A_repayment_changed_to_a_reason_releases_its_partner()
    {
        var browser = await SignedIn();
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "")), "account.csv");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Payments(), payment => payment.AccountId == Card()).Id;

        var (_, page) = await Change(browser, repayment, ("Pick", "other:One-time purchase"));

        Assert.Contains("No longer a repayment of the card: 1 payment is a question again.", page);
        Assert.Empty(Assert.Single(Store.Unplaced()).Transaction.CounterAccount);
    }

    [Fact]
    public async Task A_named_payment_of_a_later_file_releases_the_one_paired_by_amount()
    {
        var browser = await SignedIn();
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "")), "account.csv");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));

        var page = await Upload(browser,
            AccountFile(Paid("20261222", "50,00", "Incasso ING creditcard", "")), "later.csv");

        Assert.Contains("1 payment of before is no longer a repayment of the card.", page);
        Assert.Equal("Move", Assert.Single(Store.Unplaced()).Transaction.CounterName);
        AssertTransfersBothSides(1);
    }

    [Theory]
    [InlineData("", CardNumber, "Choose which card this is. Nothing of this file is saved yet.")]
    [InlineData(CardForm.New, "", "Enter the number of the card account. This file has no card number.")]
    [InlineData(CardForm.New, Joint, "This account number is already known.")]
    [InlineData(CardForm.New, CardNumber, "There is already an account with the name joint.", "joint")]
    public async Task A_card_answer_that_cannot_be_used_says_why_and_saves_nothing(
        string account, string number, string message, string name = "Card")
    {
        var browser = await SignedIn();

        var page = await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields:
        [
            ("cards[0].Key", ""), ("cards[0].Account", account), ("cards[0].Name", name),
            ("cards[0].Owner", "joint"), ("cards[0].Number", number),
        ]);

        Assert.Contains(message, page);
        Assert.Single(Store.Accounts());
        Assert.Empty(Store.Payments());
    }

    [Fact]
    public async Task Two_files_of_one_new_card_are_one_question_and_one_account()
    {
        var browser = await SignedIn();
        (string, string)[] files =
        [
            ("first.csv", CardFile(Bought("2026-12-01", "Voorbeeld", "5.00"))),
            ("second.csv", CardFile(Bought("2026-12-08", "Voorbeeld", "6.00"))),
        ];

        async Task<string> Both(params (string, string)[] fields) => WebUtility.HtmlDecode(
            await (await TemporaryHost.UploadFiles(browser, Page, files, fields)).Content.ReadAsStringAsync());

        var asked = await Both();

        Assert.Equal(2, asked.Split("Which card is this?").Length);
        Assert.Contains("data-waiting=\"0,1\"", asked);
        Assert.Contains("<button>Add and import</button>", asked);
        Assert.Empty(Store.Payments());

        await Both(NewCard());

        var card = Card();
        Assert.Equal([(card, -6m), (card, -5m)], Store.Payments()
            .Select(payment => (payment.AccountId, payment.Transaction.Amount)).OrderBy(payment => payment.Amount));
    }

    [Fact]
    public async Task A_file_with_only_repayments_is_asked_also_when_the_card_account_exists()
    {
        var browser = await SignedIn();
        var card = Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");

        var asked = await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")));

        Assert.Contains("Which card is this?", asked);
        Assert.Contains($"value=\"{card}\" selected", asked);
        Assert.Empty(Store.Payments());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_after_the_paired_payment_was_changed_again_changes_nothing(bool ownPage)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var other = AddLine("Other costs");
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Move", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        Store.Place(paid.Id, new Placement.OnLines([(line, paid.Transaction.Amount)]), new PlacedBy.Person(User));
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Unplaced()).Id;
        var url = ownPage ? $"/transacties/anders/{repayment}" : Questions;
        (string, string)[] answer = ownPage
            ? [("Pick", $"repaid:{paid.AccountId}"), ("seen", Found(await browser.GetStringAsync(url), "name=\"seen\" value=\"([^\"]*)\""))]
            : [("ids", $"{repayment}"), ("Pick", $"repaid:{paid.AccountId}")];
        if (ownPage)
        {
            Store.Place(repayment, new Placement.Outside("One-time purchase"), new PlacedBy.Person(User));
            answer[1] = ("seen", Found(await browser.GetStringAsync(url), "name=\"seen\" value=\"([^\"]*)\""));
        }

        var answered = await TemporaryHost.Submit(browser, url, url, answer);
        var saved = answered.Headers.Location!.ToString();
        var page = WebUtility.HtmlDecode(await browser.GetStringAsync(saved));
        AssertTransfersBothSides(1);
        await Change(browser, paid.Id, ("Pick", $"{other}"));
        var before = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);

        var undone = ownPage
            ? await TemporaryHost.Submit(browser, saved, Found(page, "action=\"([^\"]*handler=Undo[^\"]*)\""))
            : await TemporaryHost.Submit(browser, saved, $"{Questions}?handler=Undo",
                ("key", Found(page, "name=\"key\" value=\"([^\"]+)\"")));

        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("Nothing is changed.", said);
        Assert.Contains("somebody changed", said);
        var after = Store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);
        Assert.All(before, payment => Assert.Equal(payment.Value, after[payment.Key]));
        Assert.Equal(other, Assert.Single(after[paid.Id]).LineId);
    }

    [Fact]
    public async Task Two_repayments_with_the_same_text_are_two_questions_and_one_answer_leaves_the_other_open()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00"), Repaid("2026-12-21", "60.00")),
            fields: NewCard(key: ""));
        var joint = Store.Accounts().Single(account => account.Kind == AccountKind.Joint).Id;
        var first = Store.Unplaced()[0].Id;
        Assert.Contains("2 questions left", await browser.GetStringAsync(Questions));

        await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{first}"), ("Pick", $"repaid:{joint}"));

        Assert.NotEqual(first, Assert.Single(Store.Unplaced()).Id);
        Assert.Contains("1 question left", await browser.GetStringAsync(Questions));
    }

    [Fact]
    public async Task A_paired_payment_that_goes_to_a_line_makes_its_repayment_a_question_and_undo_pairs_again()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        _host.Services.GetRequiredService<RuleStore>().Add(
            new Rule(0, null, null, null, "Shop", false, new RuleTarget.Lines([line])), User);
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", ""), Paid("20261221", "50,00", "Shop", "")),
            "account.csv");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));
        var paired = Assert.Single(Store.Payments(), payment => payment.Transaction.CounterName == "Move").Id;
        AssertTransfersBothSides(1);

        var (saved, page) = await Change(browser, paired, ("Pick", $"{line}"));

        Assert.Contains("Pennywise asks again which account paid 1 repayment of the card.", page);
        Assert.Equal(Card(), Assert.Single(Store.Unplaced()).AccountId);
        await TemporaryHost.Submit(browser, saved, Found(page, "action=\"([^\"]*handler=Undo[^\"]*)\""));
        AssertTransfersBothSides(1);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task A_closer_repayment_of_a_later_file_takes_the_payment_and_the_earlier_one_is_asked()
    {
        var browser = await SignedIn();
        await Upload(browser, AccountFile(Paid("20261204", "50,00", "Move", "")), "account.csv");
        await Upload(browser, CardFile(Repaid("2026-12-01", "50.00")), fields: NewCard(key: ""));
        var earlier = Assert.Single(Store.Payments(), payment => payment.AccountId == Card()).Id;

        var page = await Upload(browser, CardFile(Repaid("2026-12-04", "50.00")), "later.csv",
            ("cards[0].Key", ""), ("cards[0].Account", $"{Card()}"));

        Assert.Contains("Pennywise asks again which account paid 1 repayment of the card.", page);
        Assert.Equal(earlier, Assert.Single(Store.Unplaced()).Id);
        AssertTransfersBothSides(1);
    }

    [Fact]
    public async Task A_named_payment_that_a_person_placed_keeps_its_line_until_the_repayment_is_answered()
    {
        var browser = await SignedIn();
        var line = AddLine("Card bill");
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Incasso ING creditcard", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        Store.Place(paid.Id, new Placement.OnLines([(line, paid.Transaction.Amount)]), new PlacedBy.Person(User));

        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Unplaced()).Id;
        Assert.Equal(line, Assert.Single(Store.Payments().Single(payment => payment.Id == paid.Id).Parts).LineId);
        await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{repayment}"), ("Pick", $"repaid:{paid.AccountId}"));

        AssertTransfersBothSides(1);
    }

    [Fact]
    public async Task A_card_repayment_and_a_payment_that_names_the_card_give_no_guess_for_an_own_account()
    {
        var browser = await SignedIn();
        const string unknown = "99999999999";
        await Upload(browser, AccountFile(Paid("20261221", "60,00", "Incasso ING creditcard", unknown)), "account.csv");
        var guesses = _host.Services.GetRequiredService<OwnAccountGuesses>();
        Assert.Contains(unknown, guesses.Read().Candidates());

        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));

        Assert.Empty(guesses.Read().Candidates());
        Assert.Empty(guesses.Read().Guesses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_after_the_account_of_the_earlier_transfer_is_removed_makes_a_question(bool numberTakenAgain)
    {
        var browser = await SignedIn();
        var card = Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", Pot)), "account.csv");
        var paid = Assert.Single(Store.Payments()).Id;
        var (saved, page) = await Change(browser, paid, ("Other", Pages.Transactions.Answer.Transfer), ("Account", $"{card}"));
        await Remove(browser, pot);
        if (numberTakenAgain)
            Assert.Equal(pot, Store.AddAccount(Personal, "Personal", AccountKind.Personal, "joint"));

        var said = await Undo(browser, saved, page);

        Assert.Contains("<p>Undone, but the payment is not placed as before, because what placed it is gone.</p>", said);
        Assert.Contains("<p>1 payment is a question again.</p>", said);
        Assert.Equal(paid, Assert.Single(Store.Unplaced()).Id);
    }

    [Fact]
    public async Task Undo_of_a_pair_after_the_account_is_removed_names_what_each_payment_is_now()
    {
        var browser = await SignedIn();
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        Store.Place(paid.Id, new Placement.Transfer(pot), new PlacedBy.Person(User));
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));
        var repayment = Assert.Single(Store.Unplaced()).Id;
        var answered = await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{repayment}"), ("Pick", $"repaid:{paid.AccountId}"));
        var saved = answered.Headers.Location!.ToString();
        var key = Found(await browser.GetStringAsync(saved), "name=\"key\" value=\"([^\"]+)\"");
        await Remove(browser, pot);

        var undone = await TemporaryHost.Submit(browser, saved, $"{Questions}?handler=Undo", ("key", key));

        Assert.Equal(HttpStatusCode.Redirect, undone.StatusCode);
        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("Undone: 1 repayment of the card is a transfer to Joint.", said);
        Assert.Contains("Some of what changed with it is placed differently now than before.", said);
        Assert.Contains("1 payment is a transfer to the card.", said);
        AssertTransfersBothSides(1);
    }

    [Fact]
    public async Task Undo_does_not_bring_back_a_rule_to_a_removed_account()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "NL00TEST0000000044")), "account.csv");
        var paid = Assert.Single(Store.Payments()).Id;
        await Change(browser, paid, ("Other", Pages.Transactions.Answer.Transfer), ("Account", $"{pot}"), ("Always", "true"));
        var (saved, page) = await Change(browser, paid, ("Pick", $"{line}"), ("Always", "true"));
        await Remove(browser, pot);

        var said = await Undo(browser, saved, page);

        Assert.Contains("1 payment is a question again.", said);
        Assert.Equal(paid, Assert.Single(Store.Unplaced()).Id);
        Assert.Empty(_host.Services.GetRequiredService<RuleStore>().All());
    }

    [Theory]
    [InlineData("50,00")]
    [InlineData("30,00")]
    public async Task Undo_of_an_answer_with_a_rule_names_every_payment_that_changes(string repaid)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "NL00TEST0000000044")), "account.csv");
        var paid = Assert.Single(Store.Unplaced()).Id;
        await Upload(browser, AccountFile(Paid("20261220", "30,00", "Move", "NL00TEST0000000044")), "other.csv");
        var answered = await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{paid}"), ("Lines", $"{line}"), ("Always", "true"));
        var saved = answered.Headers.Location!.ToString();
        var key = Found(await browser.GetStringAsync(saved), "name=\"key\" value=\"([^\"]+)\"");
        Assert.Empty(Store.Unplaced());
        await Upload(browser, CardFile(Repaid("2026-12-20", repaid.Replace(',', '.'))), fields: NewCard(key: ""));

        var undone = await TemporaryHost.Submit(browser, saved, $"{Questions}?handler=Undo", ("key", key));

        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("1 payment is a question again.", said);
        Assert.Contains("1 payment is a transfer to the card.", said);
        Assert.Contains("1 repayment of the card is a transfer to Joint.", said);
        AssertTransfersBothSides(1);
    }

    [Fact]
    public async Task Undo_of_a_change_with_a_rule_names_the_other_payment_that_the_rule_placed()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "NL00TEST0000000044")), "account.csv");
        var paid = Assert.Single(Store.Payments()).Id;
        var (saved, page) = await Change(browser, paid, ("Pick", $"{line}"), ("Always", "true"));
        await Upload(browser, AccountFile(Paid("20261222", "30,00", "Move", "NL00TEST0000000044")), "other.csv");
        Assert.Empty(Store.Unplaced());

        var said = await Undo(browser, saved, page);

        Assert.Contains("Undone: the payment is placed as before. Some of what changed with it is placed differently now.", said);
        Assert.Contains("1 payment is a question again.", said);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_of_the_answer_for_a_removed_account_changes_nothing(bool numberTakenAgain)
    {
        var browser = await SignedIn();
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        Store.SetPurpose(pot, new AccountPurpose(pot, []), User);
        var answered = await TemporaryHost.Submit(browser, OwnAccounts, $"{OwnAccounts}?handler=Purpose",
            ("id", $"{pot}"), ("remove", "true"));
        var saved = answered.Headers.Location!.ToString();
        var key = Found(await browser.GetStringAsync(saved), "name=\"key\" value=\"([^\"]+)\"");
        await Remove(browser, pot);
        if (numberTakenAgain)
            Assert.Equal(pot, Store.AddAccount(Personal, "Personal", AccountKind.Personal, "joint"));

        var undone = await TemporaryHost.Submit(browser, OwnAccounts, $"{OwnAccounts}?handler=Undo", ("key", key));

        Assert.Equal(HttpStatusCode.Redirect, undone.StatusCode);
        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("Not undone: Pot is removed. Nothing is changed.", said);
        Assert.Empty(Store.Purposes());
    }

    [Fact]
    public async Task Removing_an_account_says_that_its_transfer_is_now_one_to_the_card()
    {
        var browser = await SignedIn();
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", Pot)), "account.csv");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));

        var said = await Remove(browser, pot);

        Assert.Contains("Removed: Pot. 1 payment is a transfer to the card.", said);
        Assert.Contains("1 repayment of the card is a transfer to Joint.", said);
        Assert.DoesNotContain("is a question again", said);
        AssertTransfersBothSides(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_account_for_the_bills_pairs_again_and_says_what_changed(bool byChange)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var personal = Store.AddAccount(Personal, "Personal", AccountKind.Personal, "joint");
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        Store.SetPurpose(personal, new AccountPurpose(personal, [line], ShopsAnswer.All), User);
        Store.ChooseBillsAccount(personal);
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "").Replace(Joint, Personal)), "personal.csv");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));
        Assert.Empty(Store.Unplaced());

        var answered = byChange
            ? await TemporaryHost.Submit(browser, OwnAccounts, $"{OwnAccounts}?handler=Change",
                ("id", $"{pot}"), ("Name", "Pot"), ("Kind", nameof(AccountKind.Bills)), ("Owner", "joint"))
            : await TemporaryHost.Submit(browser, OwnAccounts, $"{OwnAccounts}?handler=Bills", ("bills", $"{pot}"));

        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(answered.Headers.Location!.ToString()));
        Assert.Contains("1 repayment of the card is a question again.", said);
        Assert.Contains("1 payment is on Household costs.", said);
        Assert.Equal(line, Assert.Single(Store.Payments().Single(payment => payment.AccountId == personal).Parts).LineId);
        Assert.Equal(Card(), Assert.Single(Store.Unplaced()).AccountId);
    }

    [Fact]
    public async Task A_repayment_in_a_settlement_and_its_undo_count_each_amount_once()
    {
        var browser = await SignedIn();
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "")), "account.csv");
        var paid = Assert.Single(Store.Payments());
        var settlements = _host.Services.GetRequiredService<SettlementStore>();
        var group = Assert.Single(settlements.Settle(
            [new Together(new StoredTransaction(paid.Id, paid.AccountId, paid.Transaction), [], PaidWith.PaidBack, null, 0)],
            User));

        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));

        Assert.Equal(paid.Id, Assert.Single(Store.Payments(), payment => payment.Parts is [{ SettlementId: not null }]).Id);
        Assert.Equal(Card(), Assert.Single(Store.Unplaced()).AccountId);

        settlements.Undo(group);

        AssertTransfersBothSides(1);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task Removing_an_account_names_the_line_of_a_payment_that_a_rule_placed()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", Pot)), "account.csv");
        _host.Services.GetRequiredService<RuleStore>().Add(new Rule(0, Pot, null, null, "Move", null, new RuleTarget.Lines([line])), User);

        var said = await Remove(browser, pot);

        Assert.Contains("Removed: Pot. 1 payment is on Household costs, placed by your rules.", said);
    }

    [Fact]
    public async Task Undo_of_a_batch_says_that_a_payment_is_now_a_transfer_to_the_card()
    {
        const string List = "/transacties?toon=te-doen";
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "")), "account.csv");
        var shown = WebUtility.HtmlDecode(await browser.GetStringAsync(List));
        var answered = await TemporaryHost.Submit(browser, List, "/transacties?handler=Tick",
            ("Chosen", Found(shown, "name=\"Chosen\" value=\"([^\"]+)\"")), ("line", $"{line}"), ("terug", List));
        var saved = answered.Headers.Location!.ToString();
        var key = Found(await browser.GetStringAsync(saved), "name=\"key\" value=\"([^\"]+)\"");
        await Upload(browser, CardFile(Repaid("2026-12-20", "50.00")), fields: NewCard(key: ""));

        var undone = await TemporaryHost.Submit(browser, List, "/transacties?handler=Undo", ("key", key), ("terug", List));

        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("Undone: 1 payment is a transfer to the card.", said);
        Assert.Contains("1 repayment of the card is a transfer to Joint.", said);
        Assert.DoesNotContain("is a question again", said);
        AssertTransfersBothSides(1);
    }

    [Fact]
    public async Task Undo_of_a_question_says_that_the_rule_is_gone_when_the_earlier_one_was_to_a_removed_account()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var pot = Store.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
        await Upload(browser, AccountFile(Paid("20261221", "50,00", "Move", "NL00TEST0000000044")), "account.csv");
        var paid = Assert.Single(Store.Unplaced()).Id;
        _host.Services.GetRequiredService<RuleStore>().Add(new Rule(0, "NL00TEST0000000044", null, null, null, false, new RuleTarget.Transfer(pot)), User);
        var answered = await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{paid}"), ("Lines", $"{line}"), ("Always", "true"));
        var saved = answered.Headers.Location!.ToString();
        var key = Found(await browser.GetStringAsync(saved), "name=\"key\" value=\"([^\"]+)\"");
        await Remove(browser, pot);

        var undone = await TemporaryHost.Submit(browser, saved, $"{Questions}?handler=Undo", ("key", key));

        var said = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("Undone: 1 payment is a question again. The rule of this answer is gone.", said);
        Assert.Empty(_host.Services.GetRequiredService<RuleStore>().All());
    }

    [Fact]
    public void A_payment_that_arrives_during_a_change_does_not_count_as_changed()
    {
        var late = new Payment(1, 1, new BankTransaction(
            Joint, "T1", new DateOnly(2026, 12, 21), -50m, "", "Move", "GT", "", null, null), []);

        Assert.Empty(PlacedNow.Changed([], [late]));
    }

    private async Task<string> Remove(HttpClient browser, long account)
    {
        var removed = await TemporaryHost.Submit(browser, OwnAccounts, $"{OwnAccounts}?handler=Remove", ("id", $"{account}"));
        return WebUtility.HtmlDecode(await browser.GetStringAsync(removed.Headers.Location!.ToString()));
    }

    private static async Task<string> Undo(HttpClient browser, string saved, string page)
    {
        var undone = await TemporaryHost.Submit(browser, saved, Found(page, "action=\"([^\"]*handler=Undo[^\"]*)\""));
        Assert.True(undone.StatusCode == HttpStatusCode.Redirect, $"{undone.StatusCode}");
        return WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
    }

    private void AssertRepaidBy(long repayment, long partner, long other)
    {
        var payments = Store.Payments().ToDictionary(payment => payment.Id);
        Assert.Equal(payments[partner].AccountId, Assert.Single(payments[repayment].Parts).OtherAccountId);
        Assert.Equal(Card(), Assert.Single(payments[partner].Parts).OtherAccountId);
        Assert.DoesNotContain(payments[other].Parts, part => part.OtherAccountId is not null);
    }

    private async Task<(string Saved, string Page)> Change(HttpClient browser, long id, params (string, string)[] answer)
    {
        var url = $"/transacties/anders/{id}";
        var seen = Found(await browser.GetStringAsync(url), "name=\"seen\" value=\"([^\"]*)\"");
        var answered = await TemporaryHost.Submit(browser, url, url, [.. answer, ("seen", seen)]);
        Assert.True(answered.Headers.Location is not null, WebUtility.HtmlDecode(await answered.Content.ReadAsStringAsync()));
        var saved = answered.Headers.Location!.ToString();
        return (saved, WebUtility.HtmlDecode(await browser.GetStringAsync(saved)));
    }

    private static string Found(string page, string pattern) =>
        WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(page, pattern).Groups[1].Value);

    [Fact]
    public async Task A_repayment_is_not_asked_to_the_model()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00"), Bought("2026-12-01", "Voorbeeld", "5.00")),
            fields: NewCard());
        var open = _host.Services.GetRequiredService<OpenQuestions>();

        Assert.Equal(2, open.Payments().Count);
        Assert.Equal("Voorbeeld", Assert.Single(open.ForModel()).Latest.Transaction.CounterName);
    }

    [Fact]
    public async Task A_fee_without_a_card_number_is_a_purchase_and_never_a_repayment()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Line("2026-12-20", "Voorbeeld kosten", "Miscellaneous", "Debit", "2.50", "", "")),
            fields: NewCard(key: ""));
        await Upload(browser, AccountFile(Paid("20261221", "2,50", "Move", "")), "account.csv");

        var fee = Assert.Single(Store.Payments(), payment => payment.AccountId == Card());
        Assert.Equal(CardRow.Purchase, IngCardCsv.Kind(fee.Transaction));
        Assert.All(Store.Payments(), payment => Assert.Empty(payment.Parts));
        var page = WebUtility.HtmlDecode(await browser.GetStringAsync($"{Questions}?vraag={fee.Id}"));
        Assert.Contains("Voorbeeld kosten", page);
        Assert.DoesNotContain("Is this a repayment of the card?", page);
    }

    [Fact]
    public async Task A_file_with_the_other_notation_saves_nothing_and_names_the_row()
    {
        var browser = await SignedIn();

        var page = await Upload(browser,
            CardFile(Bought("2026-12-02", "First", "12.50"), Bought("2026-12-01", "Second", "1.234,56")), fields: NewCard());

        Assert.Contains("Nothing is saved", page);
        Assert.Contains("Line 3:", page);
        Assert.Empty(Store.Payments());
        Assert.Single(Store.Accounts());
    }

    [Fact]
    public async Task Two_equal_purchases_are_both_stored_and_importing_again_stores_nothing()
    {
        var browser = await SignedIn();
        var file = CardFile(Bought("2026-12-01", "Voorbeeld", "9.99"), Bought("2026-12-01", "Voorbeeld", "9.99"));

        await Upload(browser, file, fields: NewCard());
        var again = await Upload(browser, file);

        Assert.Contains("Nothing new", again);
        Assert.Equal(2, Store.Payments().Count);
    }

    [Fact]
    public async Task A_refund_of_a_shop_lowers_its_budget_line_by_the_rule_of_the_shop()
    {
        var browser = await SignedIn();
        var line = AddLine("Clothes");
        await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld Mode", "50.00")), fields: NewCard());
        var bought = Assert.Single(Store.Payments());
        await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{bought.Id}"), ("Pick", $"{line}"), ("Always", "true"));

        await Upload(browser, CardFile(Refunded("2026-12-05", "Voorbeeld Mode", "20.00")));

        Assert.Equal(-30m, Store.Payments().SelectMany(payment => payment.Parts).Where(part => part.LineId == line)
            .Sum(part => part.Amount));
    }

    [Fact]
    public async Task A_refund_without_a_rule_offers_the_line_of_the_shop_first()
    {
        var browser = await SignedIn();
        var line = AddLine("Clothes");
        await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld Mode", "50.00")), fields: NewCard());
        await TemporaryHost.Submit(browser, Questions, Questions,
            ("ids", $"{Assert.Single(Store.Payments()).Id}"), ("Pick", $"{line}"));

        await Upload(browser, CardFile(Refunded("2026-12-05", "Voorbeeld Mode", "20.00")));

        var page = WebUtility.HtmlDecode(await browser.GetStringAsync(Questions));
        Assert.Contains("chosen last time", page);
    }

    [Fact]
    public async Task A_repayment_without_a_partner_is_asked_and_answered_with_the_account()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Repaid("2026-12-20", "60.00")), fields: NewCard(key: ""));
        var id = Assert.Single(Store.Unplaced()).Id;
        var joint = Store.Accounts().Single(account => account.Kind == AccountKind.Joint).Id;

        var page = WebUtility.HtmlDecode(await browser.GetStringAsync(Questions));
        Assert.Contains("Is this a repayment of the card?", page);
        Assert.DoesNotContain("Which cost does this pay back?", page);
        var answered = await TemporaryHost.Submit(browser, Questions, Questions, ("ids", $"{id}"), ("Pick", $"repaid:{joint}"));
        Assert.True(answered.StatusCode == HttpStatusCode.Redirect, WebUtility.HtmlDecode(await answered.Content.ReadAsStringAsync()));

        Assert.Equal(joint, Assert.Single(Assert.Single(Store.Payments()).Parts).OtherAccountId);
    }

    [Fact]
    public async Task A_new_card_is_asked_once_and_not_for_a_file_with_another_name()
    {
        var browser = await SignedIn();

        var asked = await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld", "5.00")), $"card {CardNumber}.csv");

        Assert.Contains("Which card is this?", asked);
        Assert.Contains($"value=\"{CardNumber}\"", asked);
        Assert.Empty(Store.Payments());
        Assert.Single(Store.Accounts());

        await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld", "5.00")), fields: NewCard(""));
        var later = await Upload(browser, CardFile(Bought("2026-12-08", "Voorbeeld", "6.00")), "other.csv");

        Assert.DoesNotContain("Which card is this?", later);
        Assert.Equal("1234XXXXXXXX5678", Store.Accounts().Single(account => account.Id == Card()).Number);
        Assert.Equal(2, Store.Payments().Count);
    }

    [Fact]
    public async Task A_second_card_of_an_account_is_asked_once_and_joins_that_account()
    {
        var browser = await SignedIn();
        await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld", "5.00")), fields: NewCard());
        var second = CardFile(Bought("2026-12-02", "Voorbeeld", "6.00")).Replace("5678", "9999");

        var asked = await Upload(browser, second);
        Assert.Contains("A new card", asked);
        await Upload(browser, second, fields:
            [("cards[0].Key", "1234********9999"), ("cards[0].Account", $"{Card()}")]);

        Assert.Equal(2, Store.Payments().Count(payment => payment.AccountId == Card()));
    }

    [Fact]
    public async Task Dividing_the_payment_of_a_pair_over_two_lines_makes_the_repayment_a_question_again()
    {
        var browser = await SignedIn();
        var food = AddLine("Food");
        var care = AddLine("Care");
        await Upload(browser, CardFile(Repaid("2026-12-02", "50.00")), fields: NewCard(key: ""));
        await Upload(browser, AccountFile(Paid("20261203", "50,00", "Move", "")), "account.csv");
        AssertTransfersBothSides(1);
        var paid = Assert.Single(Store.Payments(), payment => payment.AccountId != Card());
        var url = $"/transacties/rekening/{paid.Id}";
        var seen = Found(await browser.GetStringAsync($"/transacties/anders/{paid.Id}"), "name=\"seen\" value=\"([^\"]*)\"");

        var saved = await TemporaryHost.Submit(browser, url, url,
            ("seen", seen), ("Lines", $"{food}"), ("Lines", $"{care}"),
            ($"Amounts[{food}]", "30,00"), ($"Amounts[{care}]", "20,00"), ("do", "save"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([food, care], Store.Payments().Single(payment => payment.Id == paid.Id).Parts.Select(part => part.LineId!.Value));
        var repayment = Assert.Single(Store.Unplaced());
        Assert.Equal(Card(), repayment.AccountId);
        Assert.Contains("Is this a repayment of the card?",
            WebUtility.HtmlDecode(await browser.GetStringAsync($"{Questions}?vraag={repayment.Id}")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_does_not_put_back_a_payment_on_a_rule_that_is_removed_since(bool back)
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var rules = _host.Services.GetRequiredService<RuleStore>();
        var rule = rules.Add(new Rule(0, null, null, null, "Move", false, new RuleTarget.Lines([line])), User);
        await Upload(browser, CardFile(Repaid("2026-12-02", "64.95")), fields: NewCard(key: ""));
        await Upload(browser, AccountFile(Paid("20261203", "64,95", "Move", "")), "account.csv");
        var paid = Assert.Single(Store.Payments(), payment => payment.AccountId != Card());
        var repayment = Assert.Single(Store.Payments(), payment => payment.AccountId == Card());
        Assert.Equal(line, Assert.Single(paid.Parts).LineId);
        Store.Place(repayment.Id, new Placement.Outside("cadeau"), new PlacedBy.Person(User));
        var (_, page) = await Change(browser, repayment.Id, ("Pick", $"repaid:{paid.AccountId}"));
        AssertTransfersBothSides(1);
        var undo = Found(page, "action=\"(/transacties/anders/[0-9]+\\?handler=Undo[^\"]*)\"");
        Store.RemoveRule(rule, back);

        var undone = await TemporaryHost.Submit(browser, "/transacties", undo);

        var shown = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("the payment is placed as before. Some of what changed with it is placed differently now.", shown);
        Assert.Empty(Store.Payments().Single(payment => payment.Id == paid.Id).Parts);
    }

    [Fact]
    public async Task Undo_does_not_put_back_a_payment_on_a_purpose_that_is_cleared_since()
    {
        var browser = await SignedIn();
        var line = AddLine("Household costs");
        var from = Store.AddAccount(Personal, "Personal", AccountKind.Personal, "joint");
        Store.SetPurpose(from, new AccountPurpose(from, [line], ShopsAnswer.All), User);
        await Upload(browser, AccountFile(Paid("20261203", "64,95", "Move", "")).Replace(Joint, Personal), "account.csv");
        var paid = Assert.Single(Store.Payments());
        var (_, page) = await Change(browser, paid.Id, ("Other", "else"), ("Reason", "cadeau"));
        var undo = Found(page, "action=\"(/transacties/anders/[0-9]+\\?handler=Undo[^\"]*)\"");
        Store.SetPurpose(from, null, User);

        var undone = await TemporaryHost.Submit(browser, "/transacties", undo);

        var shown = WebUtility.HtmlDecode(await browser.GetStringAsync(undone.Headers.Location!.ToString()));
        Assert.Contains("the payment is not placed as before, because what placed it is gone", shown);
        Assert.Equal(paid.Id, Assert.Single(Store.Unplaced()).Id);
    }

    [Theory]
    [InlineData($"card {CardNumber}.csv", "Card 0000")]
    [InlineData("card.csv", "Card 5678")]
    public async Task The_name_of_a_new_card_has_a_suggestion(string file, string name)
    {
        var browser = await SignedIn();

        var asked = await Upload(browser, CardFile(Bought("2026-12-01", "Voorbeeld", "5.00")), file);

        Assert.Contains($"name=\"cards[0].Name\" value=\"{name}\"", asked);
    }
}
