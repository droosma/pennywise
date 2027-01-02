using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class TransactionStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";
    private const string Bills = "NL00TEST0123456789";
    private const string Savings = "1000001";

    private readonly string _root = TemporaryFolders.Create("test");
    private readonly Database _database;
    private readonly TransactionStore _store;
    private readonly long _bills;
    private readonly long _savings;

    public TransactionStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(_database, development: true);
        _store = new TransactionStore(_database);
        _bills = _store.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        _savings = _store.AddAccount(Savings, "Savings", AccountKind.Pot, "joint");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_name_is_kept_replaced_and_removed_for_its_own_key_only()
    {
        _store.NameParty("NL00ZZZ000000000001", "Insurance");
        _store.NameParty("NL00TEST0000000002", "Water");
        _store.NameParty("NL00ZZZ000000000001", "Insurance package");

        Assert.Equal("Insurance package", _store.PartyNames()["NL00ZZZ000000000001"]);
        _store.NameParty("NL00ZZZ000000000001", "");
        Assert.Equal(new Dictionary<string, string> { ["NL00TEST0000000002"] = "Water" }, _store.PartyNames());
    }

    [Fact]
    public void Accounts_are_read_back_and_a_number_is_added_only_once()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => _store.AddAccount(Bills, "Again", AccountKind.Joint, "joint"));

        Assert.Equal($"Account {Bills} is already known.", error.Message);
        Assert.Equal(
            [new Account(_bills, Bills, "Bills", AccountKind.Bills, "joint"),
             new Account(_savings, Savings, "Savings", AccountKind.Pot, "joint")],
            _store.Accounts());
    }

    [Fact]
    public void An_imported_payment_is_unplaced_and_read_back_as_it_was_in_the_file()
    {
        var payment = Payment("T1", -48.75m) with { Mandate = "MND-TEST-001", CreditorId = "NL00ZZZ000000000001" };

        var counts = _store.Import([payment], "knab.csv", Sam);

        Assert.Equal((1, 0), (counts.New, counts.Known));
        Assert.Empty(counts.Changed);
        var stored = Assert.Single(_store.Unplaced());
        Assert.Equal((_bills, payment), (stored.AccountId, stored.Transaction));
    }

    [Fact]
    public void Only_a_transfer_can_be_placed_without_a_person_or_a_rule()
    {
        var payment = _store.Import([Payment("T1", -10m)], "knab.csv", Sam).Added.Single();

        Assert.Throws<SqliteException>(
            () => _store.Place(payment.Id, new Placement.Outside("gift"), new PlacedBy.OwnAccount()));
        _store.Place(payment.Id, new Placement.Transfer(_savings), new PlacedBy.OwnAccount());

        Assert.Empty(_store.Unplaced());
    }

    [Fact]
    public void A_second_import_of_a_file_changes_no_row()
    {
        BankTransaction[] file = [Payment("T1", -10m), Payment("T2", -20m)];
        _store.Import(file, "december.csv", Sam);
        _store.Place(_store.Unplaced()[0].Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        var before = Dump();

        var counts = _store.Import(file, "december.csv", Sam);

        Assert.Equal((0, 2), (counts.New, counts.Known));
        Assert.Empty(counts.Changed);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void Of_two_files_that_overlap_each_payment_is_there_once()
    {
        _store.Import([Payment("T1", -10m), Payment("T2", -20m)], "one.csv", Sam);

        var counts = _store.Import([Payment("T2", -20m), Payment("T3", -30m)], "two.csv", Sam);

        Assert.Equal((1, 1), (counts.New, counts.Known));
        Assert.Equal(["T1", "T2", "T3"], _store.Unplaced().Select(stored => stored.Transaction.Reference));
    }

    [Fact]
    public void The_same_reference_on_another_account_is_another_payment()
    {
        var counts = _store.Import([Payment("T1", -10m), Payment("T1", 10m) with { Account = Savings }], "both.csv", Sam);

        Assert.Equal((2, 0), (counts.New, counts.Known));
    }

    [Fact]
    public void A_known_reference_with_other_facts_is_reported_and_not_stored()
    {
        var first = Payment("T1", -10m);
        _store.Import([first], "one.csv", Sam);
        BankTransaction[] others =
        [
            first with { Amount = -11m },
            first with { Date = first.Date.AddDays(1) },
            first with { CounterAccount = "NL00TEST0000000009" },
        ];

        var counts = _store.Import(others, "two.csv", Sam);

        Assert.Equal((0, 0), (counts.New, counts.Known));
        Assert.Equal(others, counts.Changed);
        Assert.Equal(first, Assert.Single(_store.Unplaced()).Transaction);
    }

    [Fact]
    public void A_file_with_an_unknown_account_stores_nothing_and_names_it()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _store.Import(
            [Payment("T1", -10m), Payment("T2", -20m) with { Account = "NL00TEST0000000007" }], "new.csv", Sam));

        Assert.Equal("Nothing is imported from new.csv. Add these accounts first: NL00TEST0000000007.", error.Message);
        Assert.Empty(_store.Unplaced());
    }

    [Fact]
    public void An_error_halfway_stores_nothing_of_the_file()
    {
        Execute("CREATE TRIGGER broken BEFORE INSERT ON bank_transaction WHEN NEW.reference = 'T2' " +
                "BEGIN SELECT RAISE(ABORT, 'broken'); END");

        var error = Assert.Throws<SqliteException>(
            () => _store.Import([Payment("T1", -10m), Payment("T2", -20m)], "half.csv", Sam));

        Assert.Contains("broken", error.Message);
        Assert.Empty(_store.Unplaced());
        Assert.Equal(0L, Scalar("SELECT count(*) FROM import_file"));
    }

    [Fact]
    public void A_payment_is_split_over_lines_and_placing_it_again_replaces_the_split()
    {
        var (first, second) = (AddLine("Water"), AddLine("Sewer"));
        var id = Imported(-100m);

        _store.Place(id, new Placement.OnLines([(first, -33.33m), (second, -66.67m)]), new PlacedBy.Rule(7));

        Assert.Empty(_store.Unplaced());
        Assert.Equal($"{first} -3333 7,{second} -6667 7", Scalar(
            "SELECT group_concat(line_id || ' ' || cents || ' ' || placed_by_rule) FROM allocation"));

        _store.Place(id, new Placement.OnLines([(second, -100m)]), new PlacedBy.Person(Sam));

        Assert.Equal($"{second} -10000 {Sam}", Scalar(
            "SELECT group_concat(line_id || ' ' || cents || ' ' || placed_by_user) FROM allocation"));
    }

    [Fact]
    public void A_transfer_and_a_payment_outside_the_budget_are_stored_with_the_whole_amount()
    {
        _store.Import([Payment("T1", -250m), Payment("T2", -5m)], "one.csv", Sam);
        var unplaced = _store.Unplaced();

        _store.Place(unplaced[0].Id, new Placement.Transfer(_savings), new PlacedBy.Person(Sam));
        _store.Place(unplaced[1].Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));

        Assert.Empty(_store.Unplaced());
        Assert.Equal($"-25000 {_savings},-500 gift", Scalar(
            "SELECT group_concat(cents || ' ' || coalesce(other_account_id, outside_reason)) FROM allocation"));
    }

    [Fact]
    public void A_placement_that_is_wrong_is_refused_and_the_old_one_stays()
    {
        var line = AddLine("Water");
        var id = Imported(-100m);
        _store.Place(id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        var before = Dump();
        (Placement Placement, string Message)[] wrong =
        [
            (new Placement.OnLines([(line, -99.99m)]), "The parts add up to € -99.99, but the amount is € -100."),
            (new Placement.OnLines([]), "The parts add up to € 0, but the amount is € -100."),
            (new Placement.OnLines([(line, -0.005m), (line, -99.995m)]), "€ -0.005 is not a whole number of cents."),
            (new Placement.OnLines([(99, -100m)]), "There is no budget line 99."),
            (new Placement.Transfer(_bills), "A transfer goes to another account than its own."),
            (new Placement.Transfer(99), "There is no account 99."),
            (new Placement.Outside(" "), "A payment outside the budget needs a reason."),
        ];

        Assert.All(wrong, item => Assert.StartsWith(item.Message, Assert.Throws<ArgumentException>(
            () => _store.Place(id, item.Placement, new PlacedBy.Person(Sam))).Message));
        Assert.StartsWith("There is no transaction 99.", Assert.Throws<ArgumentException>(
            () => _store.Place(99, new Placement.Outside("gift"), new PlacedBy.Person(Sam))).Message);
        Assert.Equal(before, Dump());
    }

    [Theory]
    [InlineData("UPDATE bank_transaction SET cents = 1")]
    [InlineData("DELETE FROM bank_transaction")]
    [InlineData("INSERT OR REPLACE INTO bank_transaction SELECT * FROM bank_transaction")]
    public void An_imported_payment_cannot_be_changed(string sql)
    {
        Imported(-10m);
        var before = Dump();

        var error = Assert.Throws<SqliteException>(() => Execute(sql));

        Assert.Contains("is as imported", error.Message);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void A_correction_is_refused_when_the_payment_was_placed_differently_since_it_was_read()
    {
        var id = Imported(-10m);
        var seen = _store.Payments().Single();
        _store.Place(id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));

        var saved = _store.Correct(seen, new Placement.Outside("party"), null, Sam);

        Assert.False(saved);
        Assert.Equal("gift", _store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public void A_removed_rule_changes_no_payment_that_a_person_placed()
    {
        var rule = new RuleStore(_database).Add(
            new Rule(0, "NL00TEST0000000001", null, null, null, false, new RuleTarget.Outside("gift")), Sam);
        var rows = _store.Import([Payment("T1", -10m), Payment("T2", -20m)], "knab.csv", Sam).Added;
        _store.Place(rows[0].Id, new Placement.Outside("gift"), new PlacedBy.Rule(rule));
        _store.Place(rows[1].Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        var byPerson = _store.Payments()[1].Parts;

        Assert.True(_store.RemoveRule(rule, backToQuestions: true));

        Assert.Equal([rows[0].Id], _store.Unplaced().Select(row => row.Id));
        Assert.Equal(byPerson, _store.Payments()[1].Parts);
        Assert.False(_store.RemoveRule(rule, backToQuestions: true));
    }

    [Fact]
    public void A_rule_that_is_already_removed_takes_no_kept_payment_back_to_the_questions()
    {
        var rule = new RuleStore(_database).Add(
            new Rule(0, "NL00TEST0000000001", null, null, null, false, new RuleTarget.Outside("gift")), Sam);
        _store.Place(Imported(-10m), new Placement.Outside("gift"), new PlacedBy.Rule(rule));
        Assert.True(_store.RemoveRule(rule, backToQuestions: false));
        var kept = Assert.Single(_store.Payments()).Parts;

        Assert.False(_store.RemoveRule(rule, backToQuestions: true));

        Assert.Equal(kept, Assert.Single(_store.Payments()).Parts);
    }

    [Fact]
    public void Payments_can_be_read_while_something_else_is_writing()
    {
        Imported(-10m);
        using var connection = _database.Open();
        using var writing = connection.BeginTransaction();

        Assert.Single(_store.Payments());
    }

    [Fact]
    public void Removing_an_account_of_a_payment_with_more_parts_makes_the_whole_payment_a_question_again()
    {
        var line = AddLine("Water");
        _store.Import([Payment("T1", -100m), Payment("T2", -5m)], "one.csv", Sam);
        var unplaced = _store.Unplaced();
        _store.Place(unplaced[0].Id, new Placement.Transfer(_savings), new PlacedBy.Person(Sam));
        _store.Place(unplaced[1].Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        Execute($"UPDATE allocation SET cents = -6000 WHERE other_account_id = {_savings}");
        Execute("INSERT INTO allocation(transaction_id, cents, line_id, placed_by_user) " +
            $"VALUES ({unplaced[0].Id}, -4000, {line}, '{Sam}')");

        Assert.True(_store.RemoveAccount(_savings, Sam));

        Assert.Equal(["T1"], _store.Unplaced().Select(row => row.Transaction.Reference));
        Assert.Equal("-500 gift", Scalar("SELECT group_concat(cents || ' ' || outside_reason) FROM allocation"));
    }

    [Fact]
    public void An_account_that_was_left_out_of_the_timeline_can_be_removed()
    {
        var camping = _store.AddAccount("1000009", "Camping", AccountKind.Pot, "joint");
        _store.HideOnTimeline(Sam, [camping]);

        Assert.True(_store.RemoveAccount(camping, Sam));

        Assert.Empty(_store.HiddenOnTimeline(Sam));
    }

    [Fact]
    public void Only_a_number_that_a_payment_has_is_remembered_as_not_an_own_account()
    {
        _store.Import([Payment("T1", -5m)], "one.csv", Sam);
        var mistyped = _store.AddAccount("1000009", "Typo", AccountKind.Pot, "joint");

        _store.ConfirmOwnAccounts([], ["1000008", "NL00TEST0000000002"], Sam);
        _store.RemoveAccount(mistyped, Sam);

        Assert.Equal(["NL00TEST0000000002"], _store.NotOwnAccounts());
    }

    [Fact]
    public void A_deposit_is_kept_with_its_person_and_month_and_is_on_no_line()
    {
        var joint = _store.AddAccount("NL00TEST0000000099", "Joint", AccountKind.Joint, "joint");
        _store.Import([Payment("T1", 1200m) with { Account = "NL00TEST0000000099" }], "one.csv", Sam);
        var id = Assert.Single(_store.Unplaced()).Id;

        _store.Place(id, new Placement.Deposit("Kim", new DateOnly(2027, 1, 20)), new PlacedBy.Person(Sam));

        var part = Assert.Single(Assert.Single(_store.Payments()).Parts);
        Assert.Equal(new PlacedPart(1200m, null, null, null, Sam, null,
            DepositPerson: "Kim", DepositMonth: new DateOnly(2027, 1, 1)), part);
        Assert.Empty(_store.PaidLines());
        Assert.Empty(_store.Unplaced());
    }

    [Theory]
    [InlineData(true, 1200, "joint")]
    [InlineData(true, 1200, "")]
    [InlineData(true, -1200, "Kim")]
    [InlineData(false, 1200, "Kim")]
    public void A_deposit_is_money_of_one_person_that_comes_in_on_the_joint_account(bool joint, decimal amount, string person)
    {
        var account = joint ? _store.AddAccount("NL00TEST0000000099", "Joint", AccountKind.Joint, "joint") : _bills;
        _store.Import([Payment("T1", amount) with { Account = _store.Accounts().Single(a => a.Id == account).Number }],
            "one.csv", Sam);
        var id = Assert.Single(_store.Unplaced()).Id;

        Assert.Throws<ArgumentException>(() =>
            _store.Place(id, new Placement.Deposit(person, new DateOnly(2027, 1, 1)), new PlacedBy.Person(Sam)));
        Assert.Single(_store.Unplaced());
    }

    [Fact]
    public void The_account_of_a_person_is_kept_and_is_not_an_own_account()
    {
        _store.Import([Payment("T1", 1200m)], "one.csv", Sam);

        _store.KeepPersonAccount("nl00 test 0000 0000 02", "Kim", Sam);

        Assert.Equal([new PersonAccount("NL00TEST0000000002", "Kim")], _store.PersonAccounts());
        Assert.Equal(["NL00TEST0000000002"], _store.NotOwnAccounts());

        _store.AddAccount("NL00TEST0000000002", "Own after all", AccountKind.Pot, "joint");

        Assert.Empty(_store.PersonAccounts());
    }

    [Fact]
    public void An_own_account_is_not_the_account_of_a_person()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _store.KeepPersonAccount(Savings, "Kim", Sam));

        Assert.Equal($"Account {Savings} is an own account.", error.Message);
        Assert.Empty(_store.PersonAccounts());
    }

    [Fact]
    public void A_rule_for_a_deposit_is_read_back_with_its_amounts()
    {
        var rules = new RuleStore(_database);
        var rule = new Rule(0, "NL00TEST0000000002", null, null, null, true, new RuleTarget.Deposit("Kim"),
            new AmountRange(1080m, 1320.50m));

        var id = rules.Add(rule, Sam);

        Assert.Equal(rule with { Id = id }, Assert.Single(rules.All()));
        Assert.Throws<ArgumentException>(() => rules.Add(rule with { Amounts = null }, Sam));
    }

    [Theory]
    [InlineData("", 1080, 1320)]
    [InlineData("joint", 1080, 1320)]
    [InlineData("Kim", 1320, 1080)]
    public void A_rule_for_a_deposit_without_one_person_or_a_possible_range_is_refused(string person, int lowest, int highest)
    {
        var rules = new RuleStore(_database);
        var rule = new Rule(0, "NL00TEST0000000002", null, null, null, true, new RuleTarget.Deposit(person),
            new AmountRange(lowest, highest));

        Assert.Throws<ArgumentException>(() => rules.Add(rule, Sam));
        Assert.Empty(rules.All());
    }

    [Fact]
    public void Another_person_for_a_known_account_replaces_the_first_one()
    {
        _store.Import([Payment("T1", 1200m)], "one.csv", Sam);
        _store.KeepPersonAccount("NL00TEST0000000002", "Kim", Sam);

        _store.KeepPersonAccount("NL00TEST0000000002", "Noor", Sam);

        Assert.Equal([new PersonAccount("NL00TEST0000000002", "Noor")], _store.PersonAccounts());
        Assert.Equal(["NL00TEST0000000002"], _store.NotOwnAccounts());
    }

    [Fact]
    public void An_account_that_was_answered_as_not_own_can_be_of_a_person()
    {
        _store.Import([Payment("T1", 1200m)], "one.csv", Sam);
        _store.ConfirmOwnAccounts([], ["NL00TEST0000000002"], Sam);

        _store.KeepPersonAccount("NL00TEST0000000002", "Kim", Sam);

        Assert.Equal([new PersonAccount("NL00TEST0000000002", "Kim")], _store.PersonAccounts());
        Assert.Equal(["NL00TEST0000000002"], _store.NotOwnAccounts());
    }

    private static BankTransaction Payment(string reference, decimal amount) => new(
        Bills, reference, new DateOnly(2026, 12, 1), amount, "NL00TEST0000000002", "Voorbeeld Water", "Incasso",
        "Termijn december", null, null);

    [Fact]
    public void An_answer_with_a_rule_for_each_text_is_undone_as_a_whole()
    {
        var water = AddLine("Water");
        var power = AddLine("Power");
        var rules = new RuleStore(_database);
        _store.Import(
        [
            Payment("T1", -10m) with { CounterName = "Voorbeeld Noord" },
            Payment("T2", -10m) with { CounterName = "Voorbeeld Zuid" },
            Payment("T3", -10m) with { CounterName = "Voorbeeld West" },
        ], "one.csv", Sam);
        var payments = _store.Unplaced();
        var target = new RuleTarget.Lines([power]);
        var conditions = Rules.Suggest(payments[0].Transaction, target) with { Shop = null, TextContains = null };
        var old = rules.Add(conditions with { Target = new RuleTarget.Lines([water]), TextContains = "Voorbeeld" }, Sam);

        var answered = _store.Answer(
            payments.Take(2).Select(payment => (payment.Id, (Placement)new Placement.OnLines([(power, -10m)]))).ToList(),
            conditions, Sam)!;

        Assert.Equal(2, answered.Rule!.Ids.Count);
        Assert.Equal(3, rules.All().Count);
        var ids = payments.Select(payment => payment.Id).ToHashSet();
        var asSaved = _store.Payments().Where(payment => ids.Contains(payment.Id)).Take(2).ToList();
        _store.Undo(asSaved, answered.Rule, answered.Paired);
        Assert.Equal(old, Assert.Single(rules.All()).Id);
    }

    private long Imported(decimal amount)
    {
        _store.Import([Payment("T1", amount)], "one.csv", Sam);
        return Assert.Single(_store.Unplaced()).Id;
    }

    private long AddLine(string name) => new BudgetStore(_database, TimeProvider.System).AddLine(
        new NewLine("joint", "House", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Yearly, null)), Sam);

    private string Dump()
    {
        using var connection = _database.Open();
        var rows = new List<string>();
        foreach (var table in new[] { "account", "import_file", "bank_transaction", "allocation" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY id";
            using var reader = command.ExecuteReader();
            var values = new object[reader.FieldCount];
            while (reader.Read())
            {
                reader.GetValues(values);
                rows.Add($"{table}: {string.Join('|', values)}");
            }
        }

        return string.Join('\n', rows);
    }

    private object? Scalar(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private void Execute(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
