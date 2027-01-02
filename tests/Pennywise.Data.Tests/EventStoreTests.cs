using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class EventStoreTests : IDisposable
{
    private const string User = "aad:t:sam";
    private const string Joint = "NL00TEST0123456789";
    private const string Shop = "NL00TEST0000000002";

    private readonly string _root = TemporaryFolders.Create("test");
    private readonly TransactionStore _transactions;
    private readonly RuleStore _rules;
    private readonly SettlementStore _settlements;
    private readonly long _food;
    private readonly long _holiday;
    private int _references;

    public EventStoreTests()
    {
        var database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(database, development: true);
        _transactions = new TransactionStore(database);
        _rules = new RuleStore(database);
        _settlements = new SettlementStore(database);
        _transactions.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
        var budget = new BudgetStore(database, TimeProvider.System);
        _food = Line(budget, "Food");
        _holiday = Line(budget, "Holiday");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Taking_an_event_apart_brings_back_what_was_placed_by_a_rule_and_by_an_answer()
    {
        var ruled = Pay(-40m);
        var answered = Pay(-30m);
        var open = Pay(-20m);
        var rule = _rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([_food])), User);
        _transactions.Place(ruled, new Placement.OnLines([(_food, -40m)]), new PlacedBy.Rule(rule));
        _transactions.Place(answered, new Placement.Outside("A present"), new PlacedBy.Person(User));
        var before = Placed();

        var change = _transactions.SaveEvent(null, " Weekend ", _holiday, false, [ruled, answered, open], User);

        Assert.Equal(-90m, _transactions.Payments().SelectMany(payment => payment.Parts)
            .Where(part => part.LineId == _holiday).Sum(part => part.Amount));
        Assert.DoesNotContain(_transactions.Payments().SelectMany(payment => payment.Parts), part => part.LineId == _food);
        Assert.Empty(_transactions.Unplaced());
        Assert.Equal("Weekend", Assert.Single(_transactions.Events()).Name);
        Assert.Equal(rule, Assert.Single(_rules.All()).Id);
        Assert.Null(_transactions.Answer([(open, new Placement.Outside("x"))], null, User));

        _transactions.TakeApart(change.Id);

        Assert.Equal(before, Placed());
        Assert.Equal([open], _transactions.Unplaced().Select(payment => payment.Id));
        Assert.Equal(rule, Assert.Single(_rules.All()).Id);
    }

    [Fact]
    public void Undo_brings_back_the_event_as_it_was_and_refuses_when_it_changed_since()
    {
        var first = Pay(-40m);
        var second = Pay(-30m);
        var made = _transactions.SaveEvent(null, "Weekend", _holiday, false, [first], User);
        var changed = _transactions.SaveEvent(made.Id, "Trip", _food, true, [first, second], User);

        Assert.False(_transactions.UndoEvent(made, User));
        Assert.True(_transactions.UndoEvent(changed, User));
        Assert.Equal(("Weekend", _holiday, 1), Assert.Single(_transactions.Events()) is var back ? (back.Name, back.LineId, back.Members.Count) : default);

        var apart = _transactions.TakeApart(made.Id)!;
        Assert.True(_transactions.UndoEvent(apart, User));
        Assert.Equal(made.Id, Assert.Single(_transactions.Events()).Id);
    }

    [Fact]
    public void Undo_refuses_when_a_payment_became_a_monthly_deposit_in_the_meantime()
    {
        var cost = Pay(-40m);
        var money = Pay(40m);
        var made = _transactions.SaveEvent(null, "Weekend", _holiday, false, [cost, money], User);
        var apart = _transactions.TakeApart(made.Id)!;
        _transactions.Place(money, new Placement.Deposit("Kim", new DateOnly(2026, 10, 1)), new PlacedBy.Person(User));

        Assert.False(_transactions.UndoEvent(apart, User));
        Assert.Empty(_transactions.Events());
    }

    [Fact]
    public void An_event_that_cannot_be_saved_says_why()
    {
        var cost = Pay(-40m);
        var money = Pay(40m);
        var advance = Pay(-25m);
        _settlements.PaidFor(advance, "Kim", User);
        var made = _transactions.SaveEvent(null, "Weekend", _holiday, false, [cost], User);

        string Said(Action save) => Assert.Throws<InvalidOperationException>(save).Message;

        Assert.Equal("Give the event a name. Nothing is saved.", Said(() => _transactions.SaveEvent(null, " ", _holiday, false, [money], User)));
        Assert.Equal("An event needs at least one cost. Nothing is saved.", Said(() => _transactions.SaveEvent(null, "A", _holiday, false, [money], User)));
        Assert.Equal("Shop is part of Weekend already. Nothing is saved.", Said(() => _transactions.SaveEvent(null, "A", _holiday, false, [cost], User)));
        Assert.Equal("Shop is settled with another payment. Nothing is saved.", Said(() => _transactions.SaveEvent(null, "A", _holiday, false, [advance], User)));
        Assert.Equal("Choose a budget line for the rest. Nothing is saved.", Said(() => _transactions.SaveEvent(made.Id, "A", 999, false, [cost], User)));
        Assert.Equal("Nothing is settled: one of these payments is part of an event.", Said(() => _settlements.PaidFor(cost, "Kim", User)));
        Assert.Single(_transactions.Events());
    }

    [Fact]
    public void In_any_order_of_making_changing_and_taking_apart_no_payment_counts_twice_and_none_is_lost()
    {
        var random = new Random(302);
        var payments = Enumerable.Range(1, 12).Select(index => Pay(index % 3 == 0 ? 15m + index : -(10m + index))).ToList();
        foreach (var id in payments.Where(id => id % 2 == 0))
        {
            var amount = _transactions.Payments().Single(payment => payment.Id == id).Transaction.Amount;
            _transactions.Place(id, new Placement.OnLines([(_food, amount)]), new PlacedBy.Person(User));
        }

        var before = Placed();
        var total = _transactions.Payments().Sum(payment => payment.Transaction.Amount);
        var eventIds = new List<long>();
        for (var step = 0; step < 150; step++)
        {
            var some = payments.Where(_ => random.Next(3) == 0).ToList();
            var action = random.Next(3);
            try
            {
                if (action == 0)
                    eventIds.Add(_transactions.SaveEvent(null, $"E{step}", _holiday, random.Next(2) == 0, some, User).Id);
                else if (action == 1 && eventIds.Count > 0)
                    _transactions.SaveEvent(eventIds[random.Next(eventIds.Count)], $"E{step}", _holiday, false, some, User);
                else if (eventIds.Count > 0)
                    _transactions.TakeApart(eventIds[random.Next(eventIds.Count)]);
            }
            catch (InvalidOperationException)
            {
            }

            var now = _transactions.Payments();
            var events = _transactions.Events();
            var members = events.SelectMany(one => one.Members).ToList();
            Assert.Equal(members.Count, members.Distinct().Count());
            Assert.Equal(payments.Count, now.Count);
            Assert.All(now.Where(payment => payment.Parts.Count > 0),
                payment => Assert.Equal(payment.Transaction.Amount, payment.Parts.Sum(part => part.Amount)));
            var expected = events.Sum(one =>
                EventSums.Of(now.Where(payment => one.Members.Contains(payment.Id))).OnLine(one.KeepLeftOver));
            Assert.Equal(expected, -now.SelectMany(payment => payment.Parts).Where(part => part.LineId == _holiday).Sum(part => part.Amount));
        }

        foreach (var one in _transactions.Events())
            _transactions.TakeApart(one.Id);

        Assert.Equal(before, Placed());
        Assert.Equal(total, _transactions.Payments().Sum(payment => payment.Transaction.Amount));
    }

    private string Placed() => string.Join('\n', _transactions.Payments()
        .Select(payment => $"{payment.Id}: {string.Join(';', payment.Parts)}"));

    private static long Line(BudgetStore budget, string name) => budget.AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Monthly, null), false), User);

    private long Pay(decimal amount)
    {
        var reference = $"R{++_references}";
        return _transactions.Import([new BankTransaction(Joint, reference, new DateOnly(2026, 10, 1 + _references % 20), amount,
            Shop, "Shop", "Overboeking", "Payment", null, null)], "made-up.csv", User).Added.Single().Id;
    }
}
