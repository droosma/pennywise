using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class SettlementStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";
    private const string Joint = "NL00TEST0123456789";
    private const string Bills = "NL00TEST0000000001";
    private const string Savings = "1000001";
    private const string Friend = "NL00TEST0000000002";

    private readonly string _root = TemporaryFolders.Create("test");
    private readonly Database _database;
    private readonly TransactionStore _transactions;
    private readonly SettlementStore _store;
    private readonly long _bills;
    private readonly long _savings;
    private int _references;

    public SettlementStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(_database, development: true);
        _transactions = new TransactionStore(_database);
        _store = new SettlementStore(_database);
        _transactions.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        _bills = _transactions.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        _savings = _transactions.AddAccount(Savings, "Savings", AccountKind.Pot, "joint");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData(PaidWith.PaidBack)]
    [InlineData(PaidWith.PassedOn)]
    public void Settling_places_all_payments_of_the_group_and_undo_makes_them_questions_again(PaidWith with)
    {
        var paid = Pay(-120m);
        var back = Pay(119.50m);

        _store.Settle([new Together(paid, [back], with, null, 0.50m)], Sam);

        Assert.Empty(_transactions.Unplaced());
        Assert.Equal(50L, Scalar("SELECT difference_cents FROM settlement"));
        var parts = _transactions.Payments().Select(payment => Assert.Single(payment.Parts)).ToList();
        var group = parts[0].SettlementId!.Value;
        Assert.Equal(
            [new PlacedPart(-120m, null, null, null, Sam, null, group),
             new PlacedPart(119.50m, null, null, null, Sam, null, group)],
            parts);

        _store.Undo(group);

        Assert.Equal([paid.Id, back.Id], _transactions.Unplaced().Select(payment => payment.Id));
    }

    [Fact]
    public void Money_from_a_pot_is_outside_the_budget_with_the_pot_as_its_place()
    {
        var paid = Pay(-1000m);
        var first = Pay(700m, Savings);
        var second = Pay(300m, Savings);

        _store.Settle([new Together(paid, [first, second], PaidWith.FromPot, _savings, 0m)], Sam);

        var parts = _transactions.Payments().Select(payment => Assert.Single(payment.Parts)).ToList();
        Assert.Equal("Paid from Savings", parts[0].Reason);
        Assert.Equal([_savings, _savings], parts.Skip(1).Select(part => part.OtherAccountId!.Value));

        _store.Undo(parts[0].SettlementId!.Value);

        Assert.Equal(3, _transactions.Unplaced().Count);
    }

    [Fact]
    public void Of_money_from_the_bills_account_only_the_transfer_is_placed()
    {
        var paid = Pay(-800m);
        var back = Pay(800m, Bills);

        _store.Settle([new Together(paid, [back], PaidWith.FromBills, _bills, 0m)], Sam);

        Assert.Equal(paid.Id, Assert.Single(_transactions.Unplaced()).Id);
        var transfer = Assert.Single(_transactions.Payments()[1].Parts);
        Assert.Equal(_bills, transfer.OtherAccountId);

        _store.Undo(transfer.SettlementId!.Value);

        Assert.Equal(2, _transactions.Unplaced().Count);
    }

    [Theory]
    [InlineData(PaidWith.FromPot)]
    [InlineData(PaidWith.PassedOn)]
    public void A_transfer_that_was_recognised_before_is_not_touched(PaidWith with)
    {
        var paid = Pay(-500m);
        var own = Pay(with == PaidWith.FromPot ? 500m : -500m, Savings);
        var other = with == PaidWith.FromPot ? paid : Pay(500m);
        _transactions.Place(own.Id, new Placement.Transfer(_savings), new PlacedBy.OwnAccount());
        var before = Parts(own.Id);
        var together = with == PaidWith.FromPot
            ? new Together(paid, [own], with, _savings, 0m)
            : new Together(other, [own], with, _savings, 0m);

        _store.Settle([together], Sam);

        Assert.Equal(before, Parts(own.Id));
        _store.Undo(Assert.Single(Parts(other.Id)).SettlementId!.Value);
        Assert.Equal(before, Parts(own.Id));
        Assert.Contains(_transactions.Unplaced(), payment => payment.Id == other.Id);
    }

    [Fact]
    public void A_tick_leaves_a_recognised_transfer_of_a_settlement_as_it_was()
    {
        var paid = Pay(-500m);
        var own = Pay(500m, Savings);
        _transactions.Place(own.Id, new Placement.Transfer(_savings), new PlacedBy.OwnAccount());
        _store.Settle([new Together(paid, [own], PaidWith.FromPot, _savings, 0m)], Sam);
        var seen = _transactions.Payments().Single(payment => payment.Id == own.Id);
        var line = AddLine("Maintenance");

        var ticked = _transactions.PlaceTicked([(seen, new Placement.OnLines([(line, 500m)]))], [], Sam);

        Assert.Empty(ticked.Changed);
        Assert.Equal(seen.Parts, Parts(own.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_bills_transfer_that_is_placed_already_stores_no_new_settlement(bool recognisedBefore)
    {
        var paid = Pay(-800m);
        var back = Pay(800m, Bills);
        var together = new Together(paid, [back], PaidWith.FromBills, _bills, 0m);
        if (recognisedBefore)
            _transactions.Place(back.Id, new Placement.Transfer(_bills), new PlacedBy.OwnAccount());
        else
            _store.Settle([together], Sam);
        var before = Dump();
        var settlements = Scalar("SELECT count(*) FROM settlement");

        _store.Settle([together], Sam);

        Assert.Equal(before, Dump());
        Assert.Equal(settlements, Scalar("SELECT count(*) FROM settlement"));
    }

    [Fact]
    public void Settling_and_undoing_leaves_every_other_payment_as_it_was()
    {
        var line = AddLine("Water");
        var onLine = Pay(-40m);
        _transactions.Place(onLine.Id, new Placement.OnLines([(line, -40m)]), new PlacedBy.Person(Sam));
        var outside = Pay(-15m);
        _transactions.Place(outside.Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        Pay(-12m);
        var first = new Together(Pay(-120m), [Pay(120m)], PaidWith.PaidBack, null, 0m);
        var second = new Together(Pay(-60m), [Pay(60m)], PaidWith.PaidBack, null, 0m);
        var before = Dump();
        var sums = LineSums();

        _store.Settle([first, second], Sam);

        Assert.Equal(sums, LineSums());
        var groups = new[] { first, second }.Select(group => Parts(group.Payment.Id)[0].SettlementId!.Value).ToList();
        _store.Undo(groups[0]);
        Assert.Equal(groups[1], Parts(second.Payment.Id)[0].SettlementId);
        _store.Undo(groups[1]);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void A_group_with_a_payment_that_was_placed_before_stores_nothing()
    {
        var paid = Pay(-120m);
        var back = Pay(120m);
        _transactions.Place(back.Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        var before = Dump();

        var error = Assert.Throws<InvalidOperationException>(
            () => _store.Settle([new Together(paid, [back], PaidWith.PaidBack, null, 0m)], Sam));

        Assert.Equal("Nothing is settled: one of these payments is placed already. Load the page again.", error.Message);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void A_deposit_that_was_placed_before_stores_nothing()
    {
        var deposit = Pay(600m);
        _transactions.Place(deposit.Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        var group = new Together(Pay(-120m), [Pay(120m)], PaidWith.PaidBack, null, 0m);
        var before = Dump();

        var error = Assert.Throws<InvalidOperationException>(() => _store.Settle(
            [group], Sam, [(deposit.Id, new Placement.Deposit("Kim", new DateOnly(2026, 3, 1)))]));

        Assert.StartsWith("A deposit was placed in the meantime, so nothing is saved.", error.Message);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void An_error_at_the_third_group_of_five_stores_nothing()
    {
        var groups = Enumerable.Range(1, 5)
            .Select(index => new Together(Pay(-10m * index), [Pay(10m * index)], PaidWith.PaidBack, null, 0m))
            .ToList();
        Execute("CREATE TRIGGER broken BEFORE INSERT ON allocation " +
                $"WHEN NEW.transaction_id = {groups[2].Payment.Id} BEGIN SELECT RAISE(ABORT, 'broken'); END");

        var error = Assert.Throws<SqliteException>(() => _store.Settle(groups, Sam));

        Assert.Contains("broken", error.Message);
        Assert.Equal(10, _transactions.Unplaced().Count);
        Assert.Equal(0L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Fact]
    public void Placing_a_settled_payment_elsewhere_makes_the_rest_of_its_group_questions_again()
    {
        var paid = Pay(-120m);
        var back = Pay(120m);
        _store.Settle([new Together(paid, [back], PaidWith.PaidBack, null, 0m)], Sam);
        var seen = _transactions.Payments()[0];

        Assert.True(_transactions.Correct(seen, new Placement.Outside("gift"), null, Sam));

        Assert.Equal("gift", Assert.Single(Parts(paid.Id)).Reason);
        Assert.Equal(back.Id, Assert.Single(_transactions.Unplaced()).Id);
    }

    [Fact]
    public void An_advance_stays_open_for_what_did_not_come_back_yet()
    {
        var paid = Pay(-100m);

        _store.PaidFor(paid.Id, " Kim ", Sam);

        Assert.Empty(_transactions.Unplaced());
        var advance = Assert.Single(_store.Open());
        Assert.Equal(new Advance(advance.Id, paid.Id, "Kim", 100m, 0m, paid.Transaction.Date), advance);

        _store.Settle([new Together(paid, [Pay(60m)], PaidWith.PaidBack, null, 0m, "Kim")], Sam);

        Assert.Equal(advance with { Back = 60m }, Assert.Single(_store.Open()));

        _store.Settle([new Together(paid, [Pay(40m)], PaidWith.PaidBack, null, 0m, "Kim")], Sam);

        Assert.Empty(_store.Open());
        Assert.Empty(_transactions.Unplaced());
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(99.50, 0.50)]
    public void An_advance_is_closed_when_all_or_all_but_a_small_difference_came_back(decimal came, decimal difference)
    {
        var paid = Pay(-100m);
        _store.PaidFor(paid.Id, "Kim", Sam);

        _store.Settle([new Together(paid, [Pay(came)], PaidWith.PaidBack, null, 0m, "Kim")], Sam);

        Assert.Empty(_store.Open());
        Assert.Equal(difference, Assert.Single(_store.All()).Difference);
    }

    [Fact]
    public void The_difference_of_an_advance_stays_right_when_a_repayment_is_settled_again()
    {
        var paid = Pay(-100m);
        var first = Pay(60m);
        _store.PaidFor(paid.Id, "Kim", Sam);
        _store.Settle([new Together(paid, [first], PaidWith.PaidBack, null, 0m, "Kim")], Sam);
        _store.Settle([new Together(paid, [Pay(39.50m)], PaidWith.PaidBack, null, 0.50m, "Kim")], Sam);

        _store.Undo(Parts(first.Id)[0].SettlementId!.Value);
        _store.Settle([new Together(paid, [first], PaidWith.PaidBack, null, 0.50m, "Kim")], Sam);

        Assert.Equal(0.50m, Assert.Single(_store.All()).Difference);
    }

    [Fact]
    public void Undoing_a_repayment_opens_the_advance_again_and_undoing_the_advance_takes_all_back()
    {
        var paid = Pay(-100m);
        var back = Pay(100m);
        _store.PaidFor(paid.Id, "Kim", Sam);
        var advance = Assert.Single(_store.Open());
        var repayment = new Together(paid, [back], PaidWith.PaidBack, null, 0m, "Kim");
        _store.Settle([repayment], Sam);

        _store.Undo(Parts(back.Id)[0].SettlementId!.Value);

        Assert.Equal(advance, Assert.Single(_store.Open()));
        Assert.Equal(back.Id, Assert.Single(_transactions.Unplaced()).Id);

        _store.Settle([repayment], Sam);
        _store.Undo(advance.Id);

        Assert.Empty(_store.Open());
        Assert.Equal([paid.Id, back.Id], _transactions.Unplaced().Select(payment => payment.Id));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Theory]
    [InlineData(-10, " ", "Say who the payment was for.")]
    [InlineData(10, "Kim", "Only money that went out can be paid for somebody.")]
    public void An_advance_that_cannot_be_one_is_refused(decimal amount, string person, string message)
    {
        var payment = Pay(amount);

        var error = Assert.ThrowsAny<Exception>(() => _store.PaidFor(payment.Id, person, Sam));

        Assert.StartsWith(message, error.Message);
        Assert.Single(_transactions.Unplaced());
        Assert.Empty(_store.Open());
    }

    [Fact]
    public void A_payment_that_is_placed_cannot_become_an_advance()
    {
        var payment = Pay(-10m);
        _transactions.Place(payment.Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));

        var error = Assert.Throws<InvalidOperationException>(() => _store.PaidFor(payment.Id, "Kim", Sam));

        Assert.Equal("This payment is placed already. Load the page again.", error.Message);
        Assert.Equal("gift", Assert.Single(Parts(payment.Id)).Reason);
    }

    [Theory]
    [InlineData(102, "Nothing is settled: more came back than is still open.")]
    [InlineData(-5, "Nothing is settled: only money that came in pays an advance back.")]
    public void A_repayment_that_does_not_fit_the_advance_stores_nothing(decimal came, string message)
    {
        var paid = Pay(-100m);
        _store.PaidFor(paid.Id, "Kim", Sam);
        var back = Pay(came);
        var before = Dump();

        var error = Assert.Throws<InvalidOperationException>(
            () => _store.Settle([new Together(paid, [back], PaidWith.PaidBack, null, 0m)], Sam));

        Assert.Equal(message, error.Message);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void An_advance_that_came_back_takes_no_more()
    {
        var paid = Pay(-100m);
        _store.PaidFor(paid.Id, "Kim", Sam);
        _store.Settle([new Together(paid, [Pay(100m)], PaidWith.PaidBack, null, 0m)], Sam);
        var again = Pay(100m);

        var error = Assert.Throws<InvalidOperationException>(
            () => _store.Settle([new Together(paid, [again], PaidWith.PaidBack, null, 0m)], Sam));

        Assert.Equal("Nothing is settled: this advance has come back already.", error.Message);
        Assert.Equal(again.Id, Assert.Single(_transactions.Unplaced()).Id);
    }

    [Fact]
    public void Correcting_a_recognised_transfer_after_settling_makes_the_rest_of_its_group_questions_again()
    {
        var (paid, own) = SettledFromSavings(new PlacedBy.OwnAccount());
        var seen = _transactions.Payments().Single(payment => payment.Id == own.Id);

        Assert.True(_transactions.Correct(seen, new Placement.Outside("gift"), null, Sam));

        Assert.Equal("gift", Assert.Single(Parts(own.Id)).Reason);
        Assert.Equal(paid.Id, Assert.Single(_transactions.Unplaced()).Id);
        Assert.Equal(0L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Fact]
    public void Taking_back_the_answer_that_made_a_settled_transfer_takes_the_group_apart()
    {
        var (paid, own) = SettledFromSavings(new PlacedBy.Person(Sam));

        _transactions.Undo([_transactions.Payments().Single(payment => payment.Id == own.Id)], null);

        Assert.Equal([paid.Id, own.Id], _transactions.Unplaced().Select(payment => payment.Id));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Fact]
    public void Removing_the_rule_that_placed_a_settled_transfer_takes_the_group_apart()
    {
        var rule = _transactions.Answer([], new Rule(0, "", "K Voorbeeld", "", null, null,
            new RuleTarget.Transfer(_savings)), Sam)!.Rule!.Id;
        var (paid, own) = SettledFromSavings(new PlacedBy.Rule(rule));

        Assert.True(_transactions.RemoveRule(rule, backToQuestions: true));

        Assert.Equal([paid.Id, own.Id], _transactions.Unplaced().Select(payment => payment.Id));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Theory]
    [InlineData(true, PaidWith.FromPot)]
    [InlineData(false, PaidWith.FromPot)]
    [InlineData(true, PaidWith.FromBills)]
    public void A_transfer_of_one_settlement_cannot_settle_a_second_payment(bool recognisedBefore, PaidWith second)
    {
        var account = second == PaidWith.FromBills ? _bills : _savings;
        var counter = second == PaidWith.FromBills ? Bills : Savings;
        var paid = Pay(-500m);
        var own = Pay(500m, counter);
        if (recognisedBefore)
            _transactions.Place(own.Id, new Placement.Transfer(account), new PlacedBy.OwnAccount());
        var first = second == PaidWith.FromBills ? PaidWith.FromPot : second;
        _store.Settle([new Together(paid, [own], first, account, 0m)], Sam);
        var another = Pay(-500m);
        var before = Dump();

        var error = Assert.Throws<InvalidOperationException>(
            () => _store.Settle([new Together(another, [own], second, account, 0m)], Sam));

        Assert.Equal("Nothing is settled: one of these payments is placed already. Load the page again.", error.Message);
        Assert.Equal(before, Dump());
        Assert.Equal(1L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Fact]
    public void A_repayment_of_an_advance_that_was_placed_before_stores_nothing()
    {
        var paid = Pay(-100m);
        _store.PaidFor(paid.Id, "Kim", Sam);
        var back = Pay(100m);
        _transactions.Place(back.Id, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        var before = Dump();

        var error = Assert.Throws<InvalidOperationException>(
            () => _store.Settle([new Together(paid, [back], PaidWith.PaidBack, null, 0m)], Sam));

        Assert.Equal("Nothing is settled: one of these payments is placed already. Load the page again.", error.Message);
        Assert.Equal(before, Dump());
        Assert.Equal(1L, Scalar("SELECT count(*) FROM settlement"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removing_the_account_of_a_settled_transfer_takes_the_group_apart(bool recognisedBefore)
    {
        var paid = Pay(-500m);
        var own = Pay(500m, Savings);
        if (recognisedBefore)
            _transactions.Place(own.Id, new Placement.Transfer(_savings), new PlacedBy.OwnAccount());
        _store.Settle([new Together(paid, [own], PaidWith.FromPot, _savings, 0m)], Sam);

        Assert.True(_transactions.RemoveAccount(_savings, Sam));

        Assert.Equal([paid.Id, own.Id], _transactions.Unplaced().Select(payment => payment.Id));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM settlement"));
    }

    private (StoredTransaction Paid, StoredTransaction Own) SettledFromSavings(PlacedBy by)
    {
        var paid = Pay(-500m);
        var own = Pay(500m, Savings);
        _transactions.Place(own.Id, new Placement.Transfer(_savings), by);
        _store.Settle([new Together(paid, [own], PaidWith.FromPot, _savings, 0m)], Sam);
        return (paid, own);
    }

    private StoredTransaction Pay(decimal amount, string counter = Friend)
    {
        var row = new BankTransaction(Joint, $"T{++_references}", new DateOnly(2026, 12, 1), amount, counter,
            "K Voorbeeld", "Overboeking", "Kaartjes", null, null);
        return _transactions.Import([row], "one.csv", Sam).Added.Single();
    }

    private long AddLine(string name) => new BudgetStore(_database, TimeProvider.System).AddLine(
        new NewLine("joint", "House", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Yearly, null)), Sam);

    private IReadOnlyList<PlacedPart> Parts(long id) => _transactions.Payments().Single(payment => payment.Id == id).Parts;

    private List<(long, decimal)> LineSums() => _transactions.Payments()
        .SelectMany(payment => payment.Parts)
        .Where(part => part.LineId is not null)
        .GroupBy(part => part.LineId!.Value)
        .Select(line => (line.Key, line.Sum(part => part.Amount)))
        .ToList();

    private string Dump() => string.Join('\n', _transactions.Payments()
        .Select(payment => $"{payment.Id}: {string.Join(';', payment.Parts)}"));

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
