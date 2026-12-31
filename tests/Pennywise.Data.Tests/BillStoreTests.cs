using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class BillStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";
    private const string Account = "NL00TEST0123456789";
    private const string Insurer = "NL00TEST0000000002";

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;
    private readonly TransactionStore _store;
    private readonly RuleStore _rules;
    private readonly BudgetStore _budget;
    private readonly long _building;
    private readonly long _contents;
    private readonly long _liability;

    public BillStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(_database, development: true);
        _store = new TransactionStore(_database);
        _rules = new RuleStore(_database);
        _budget = new BudgetStore(_database, TimeProvider.System);
        _store.AddAccount(Account, "Bills", AccountKind.Bills, "joint");
        _building = AddLine("Building");
        _contents = AddLine("Contents");
        _liability = AddLine("Liability");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_single_invoice_with_three_parts_makes_no_rule()
    {
        var payment = Import("T1", "2026-02-01", -119.10m);

        var made = _store.SayWhatIsInIt(payment, Three(41.20m), null, Sam);

        Assert.Null(made);
        Assert.Empty(_rules.All());
        var bill = Assert.Single(_rules.Bills());
        Assert.Equal((Insurer, (DateOnly?)null), (bill.PartyKey, bill.From));
        Assert.Equal(Three(41.20m), bill.Parts);
        Assert.Equal(
            [(-41.20m, _building, false), (-14.35m, _contents, false), (-61.45m, _liability, false), (-2.10m, null, true)],
            Placed(payment));
    }

    [Fact]
    public void Parts_for_every_time_become_the_target_of_a_rule_for_the_company()
    {
        var payment = Import("T1", "2026-02-01", -117m);

        var made = _store.SayWhatIsInIt(payment, Three(41.20m), new DateOnly(2026, 1, 1), Sam);

        var rule = Assert.Single(_rules.All());
        Assert.Equal(made!.Id, rule.Id);
        Assert.Equal((new RuleTarget.Bill(Insurer), Insurer, (bool?)false), (rule.Target, rule.CounterAccount, rule.MoneyIn));
        Assert.DoesNotContain(Placed(payment), part => part.Unknown);
    }

    [Fact]
    public void Placed_payments_keep_their_division_until_the_user_divides_them_again()
    {
        var february = Import("T1", "2026-02-01", -117m);
        _store.SayWhatIsInIt(february, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        var march = Import("T2", "2026-03-01", -119.10m);
        var april = Import("T3", "2026-04-01", -119.10m);
        PlaceByRule(march);
        PlaceByRule(april);
        var before = Placed(april);

        _store.SayWhatIsInIt(march, Three(43.30m), new DateOnly(2026, 3, 1), Sam);

        Assert.Equal(before, Placed(april));
        Assert.Single(_rules.All());
        Assert.Equal(1, _store.DivideAgain(Insurer, _budget.Lines(), Sam));
        Assert.Equal((-41.20m, _building, false), Placed(february)[0]);
        Assert.Equal((-43.30m, _building, false), Placed(april)[0]);
        Assert.DoesNotContain(Placed(april), part => part.Unknown);
        Assert.Equal(0, _store.DivideAgain(Insurer, _budget.Lines(), Sam));
    }

    [Fact]
    public void Dividing_again_leaves_a_single_invoice_and_a_payment_outside_the_budget()
    {
        var invoice = Import("T1", "2026-02-01", -80m);
        var gift = Import("T2", "2026-02-02", -25m);
        var other = Import("T3", "2026-02-03", -117m);
        _store.SayWhatIsInIt(invoice, [new BillPart(_contents, 80m)], null, Sam);
        _store.Place(gift, new Placement.Outside("gift"), new PlacedBy.Person(Sam));
        _store.SayWhatIsInIt(other, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        var before = _store.Payments().SelectMany(payment => payment.Parts).ToList();

        Assert.Equal(0, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal(before, _store.Payments().SelectMany(payment => payment.Parts));
    }

    [Fact]
    public void Dividing_again_leaves_a_repaid_bill()
    {
        var first = Import("T1", "2026-02-01", -117m);
        _store.SayWhatIsInIt(first, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        var repaid = Import("T2", "2026-03-01", -119.10m);
        var settlements = new SettlementStore(_database);
        settlements.PaidFor(repaid, "Alex", Sam);
        var back = Import("T3", "2026-03-02", 119.10m);
        var payment = _store.Unplaced().Single(stored => stored.Id == back);
        var advance = _store.Payments().Single(stored => stored.Id == repaid);
        settlements.Settle(
            [new Together(new StoredTransaction(advance.Id, advance.AccountId, advance.Transaction), [payment],
                PaidWith.PaidBack, null, 0m)], Sam);
        var before = Placed(repaid);

        Assert.Equal(0, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal(before, Placed(repaid));
        Assert.Empty(settlements.Open());
    }

    [Fact]
    public void Dividing_again_leaves_a_payment_placed_by_hand_on_a_line_that_is_not_in_the_bill()
    {
        var first = Import("T1", "2026-02-01", -117m);
        _store.SayWhatIsInIt(first, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        var oneOff = Import("T2", "2026-03-01", -385m);
        _store.Place(oneOff, new Placement.OnLines([(AddLine("Repairs"), -385m)]), new PlacedBy.Person(Sam));
        var before = Placed(oneOff);

        Assert.Equal(0, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal(before, Placed(oneOff));
    }

    [Fact]
    public void Dividing_again_leaves_a_payment_that_another_rule_of_the_company_placed()
    {
        var first = Import("T1", "2026-02-01", -117m, mandate: "PACKAGE");
        _store.SayWhatIsInIt(first, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        _rules.Add(new Rule(0, Insurer, null, "HEALTH", null, false, new RuleTarget.Lines([AddLine("Health")])), Sam);
        var health = Import("T2", "2026-03-01", -300m, mandate: "HEALTH");
        PlaceByRule(health);
        var before = Placed(health);

        Assert.Equal(0, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal(before, Placed(health));
    }

    [Fact]
    public void Dividing_again_leaves_a_payment_when_a_line_of_the_bill_is_stopped_on_its_date()
    {
        var guessed = Import("T1", "2026-03-01", -117m);
        _store.Place(guessed, new Placement.OnLines([(_building, -117m)]), new PlacedBy.Person(Sam));
        var earlier = Import("T2", "2026-02-01", -117m);
        _store.SayWhatIsInIt(earlier, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        _budget.StopLine(_liability, new DateOnly(2026, 3, 1), Sam);
        var before = Placed(guessed);

        Assert.Equal(0, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal(before, Placed(guessed));
    }

    [Fact]
    public void Dividing_again_divides_a_guess_by_hand_over_the_lines_of_the_bill()
    {
        var guessed = Import("T1", "2026-02-01", -117m);
        _store.Place(guessed, new Placement.OnLines([(_building, -117m)]), new PlacedBy.Person(Sam));
        var later = Import("T2", "2026-03-01", -117m);
        _store.SayWhatIsInIt(later, Three(41.20m), new DateOnly(2026, 1, 1), Sam);

        Assert.Equal(1, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal((-41.20m, _building, false), Placed(guessed)[0]);
    }

    [Fact]
    public void A_later_answer_for_every_time_lets_a_single_invoice_be_divided_again()
    {
        var payment = Import("T1", "2026-02-01", -117m);
        _store.SayWhatIsInIt(payment, [new BillPart(_contents, 117m)], null, Sam);
        _store.SayWhatIsInIt(payment, Three(41.20m), new DateOnly(2026, 1, 1), Sam);
        _store.SayWhatIsInIt(Import("T2", "2026-03-01", -119.10m), Three(43.30m), new DateOnly(2026, 2, 1), Sam);

        Assert.Equal(1, _store.DivideAgain(Insurer, _budget.Lines(), Sam));

        Assert.Equal((-43.30m, _building, false), Placed(payment)[0]);
    }

    [Fact]
    public void Parts_for_every_time_cannot_start_after_the_payment()
    {
        var payment = Import("T1", "2026-02-01", -117m);

        var error = Assert.Throws<ArgumentException>(
            () => _store.SayWhatIsInIt(payment, Three(41.20m), new DateOnly(2026, 3, 1), Sam));

        Assert.StartsWith("Parts for every time cannot start after the date of this payment.", error.Message);
        Assert.Empty(_rules.Bills());
        Assert.Single(_store.Unplaced());
    }

    [Fact]
    public void A_correction_cannot_start_before_the_parts_that_already_count_for_the_payment()
    {
        var payment = Import("T1", "2026-02-01", -117m);
        _store.SayWhatIsInIt(payment, Three(41.20m), new DateOnly(2026, 2, 1), Sam);
        var before = Placed(payment);

        var error = Assert.Throws<ArgumentException>(
            () => _store.SayWhatIsInIt(payment, Three(43.30m), new DateOnly(2026, 1, 1), Sam));

        Assert.StartsWith(
            "Parts from 1 February 2026 already count for this payment. Start on or after that date.", error.Message);
        Assert.Single(_rules.Bills());
        Assert.Equal(before, Placed(payment));
    }

    [Theory]
    [InlineData(117, "Only a payment that went out has parts.")]
    [InlineData(-117, "Each part names another budget line and has an amount.")]
    public void Parts_that_cannot_be_are_refused_and_nothing_changes(int amount, string message)
    {
        var payment = Import("T1", "2026-02-01", amount);
        BillPart[] parts = amount > 0 ? [new(_building, 117m)] : [new(_building, 60m), new(_building, 57m)];

        var error = Assert.Throws<ArgumentException>(() => _store.SayWhatIsInIt(payment, parts, null, Sam));

        Assert.StartsWith(message, error.Message);
        Assert.Empty(_rules.Bills());
        Assert.Single(_store.Unplaced());
    }

    [Fact]
    public void Parts_of_a_payment_without_a_company_count_only_for_that_payment()
    {
        var payment = Import("T1", "2026-02-01", -117m, counter: "");

        var error = Assert.Throws<ArgumentException>(
            () => _store.SayWhatIsInIt(payment, Three(41.20m), new DateOnly(2026, 1, 1), Sam));

        Assert.StartsWith("This payment names no company, so its parts count only for this payment.", error.Message);
        Assert.Single(_store.Unplaced());
    }

    private BillPart[] Three(decimal building) =>
        [new(_building, building), new(_contents, 14.35m), new(_liability, 61.45m)];

    private List<(decimal Amount, long? Line, bool Unknown)> Placed(long id) =>
        _store.Payments().Single(payment => payment.Id == id).Parts
            .Select(part => (part.Amount, part.LineId, part.Unknown)).ToList();

    private void PlaceByRule(long id)
    {
        var payment = _store.Unplaced().Single(stored => stored.Id == id);
        var (placement, rule) = Rules.Place(
            payment.Transaction, _store.Accounts(), _rules.All(), _budget.Lines(), _rules.Bills())!.Value;
        _store.Place(id, placement, new PlacedBy.Rule(rule!.Value));
    }

    private long Import(string reference, string date, decimal amount, string counter = Insurer, string? mandate = null) =>
        _store.Import(
            [new BankTransaction(Account, reference, DateOnly.Parse(date), amount, counter, "Voorbeeld Insurer",
                "Incasso", "Package", mandate, null)], "knab.csv", Sam).Added.Single().Id;

    private long AddLine(string name) => _budget.AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.Yearly, null)), Sam);
}
