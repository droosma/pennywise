using System.Globalization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class BudgetStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";
    private const string Kim = "aad:t:kim";
    private static readonly DateOnly March1 = new(2027, 3, 1);
    private static readonly DateOnly July1 = new(2027, 7, 1);

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;
    private readonly Clock _clock = new() { Now = new DateTimeOffset(2027, 1, 4, 10, 30, 0, TimeSpan.Zero) };
    private readonly BudgetStore _store;

    public BudgetStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(_database, development: true);
        _store = new BudgetStore(_database, _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void An_added_line_is_read_back_as_it_was_entered()
    {
        var id = _store.AddLine(
            new NewLine("joint", "House", "Mortgage", "Interest", LineKind.Bill,
                new AmountVersion(512.34m, Rhythm.EveryWeeks(4), null)), Sam);

        var line = Assert.Single(_store.Lines());

        Assert.Equal((id, "joint", "House", "Mortgage", "Interest", LineKind.Bill),
            (line.Id, line.Owner, line.Group, line.Name, line.Part, line.Kind));
        Assert.Null(line.StoppedFrom);
        Assert.Equal([new AmountVersion(512.34m, Rhythm.EveryWeeks(4), null)], line.Versions);
    }

    [Fact]
    public void Filling_an_empty_budget_saves_all_rows_or_none()
    {
        var water = new NewLine("joint", "House", "Water", null, LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null));
        var wrong = water with { Name = "Gas", Amount = new AmountVersion(1.005m, Rhythm.Monthly, null) };

        Assert.Throws<ArgumentException>(() => _store.FillEmpty([water, wrong], [], Sam));
        Assert.Empty(_store.Lines());
        Assert.Empty(_store.Changes());

        Assert.True(_store.FillEmpty([water], [new Income("Sam", 100m, null)], Sam));
        Assert.False(_store.FillEmpty([water], [], Sam));
        Assert.Single(_store.Lines());
        Assert.Single(_store.Incomes());
    }

    [Fact]
    public void A_budget_with_only_an_income_is_not_filled()
    {
        _store.AddIncome(new Income("Sam", 100m, null), Sam);

        Assert.False(_store.FillEmpty(
            [new NewLine("joint", "House", "Water", null, LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null))], [], Sam));
        Assert.Empty(_store.Lines());
    }

    [Fact]
    public void A_corrected_kind_and_owner_keep_the_line_its_versions_and_its_old_history()
    {
        var id = AddInsurance();
        var before = Assert.Single(_store.Changes());
        var written = 0;
        _store.Written += () => written++;

        _store.CorrectLine(id, "Kim", LineKind.Reserve, Kim, "typed wrong", before.Id);

        var line = Assert.Single(_store.Lines());
        Assert.Equal((id, "Kim", LineKind.Reserve), (line.Id, line.Owner, line.Kind));
        Assert.Equal([Yearly(600m, null)], line.Versions);
        var changes = _store.Changes();
        Assert.Equal(before, changes[0]);
        var correction = changes[1];
        Assert.Equal((ChangeKind.LineCorrected, Kim, "typed wrong"), (correction.Kind, correction.UserId, correction.Note));
        Assert.Equal(new ChangeValue(Owner: "joint", Kind: LineKind.Bill), correction.Old);
        Assert.Equal(new ChangeValue(Owner: "Kim", Kind: LineKind.Reserve), correction.New);
        Assert.Equal(1, written);
        Assert.Throws<ChangedMeanwhileException>(() => _store.CorrectLine(id, "joint", LineKind.Bill, Kim, null, before.Id));
    }

    [Fact]
    public void What_was_set_aside_at_the_start_is_kept_from_reserve_to_bill_and_back()
    {
        var id = AddInsurance();
        var balances = new BalanceStore(_database);
        var start = new ReserveStart(new DateOnly(2027, 1, 1), 125m);
        _store.CorrectLine(id, "joint", LineKind.Reserve, Sam, null, _store.Changes()[^1].Id);
        balances.Save(new PotSettings(0m, new Dictionary<long, ReserveStart> { [id] = start },
            new Dictionary<long, int?>()), 0);

        _store.CorrectLine(id, "joint", LineKind.Bill, Sam, null, _store.Changes()[^1].Id);
        _store.CorrectLine(id, "joint", LineKind.Reserve, Sam, null, _store.Changes()[^1].Id);

        Assert.Equal(start, balances.ReserveStarts()[id]);
    }

    [Fact]
    public void A_changed_amount_keeps_the_old_version()
    {
        var id = AddInsurance();

        _store.ChangeAmount(id, Yearly(660m, March1), "new policy", Kim);

        var line = Assert.Single(_store.Lines());
        Assert.Equal([Yearly(600m, null), Yearly(660m, March1)], line.Versions);
        Assert.Equal(600m, line.On(March1.AddDays(-1))!.Amount);
        Assert.Equal(660m, line.On(March1)!.Amount);
    }

    [Fact]
    public void Of_two_versions_with_the_same_start_date_the_last_one_counts_and_both_stay()
    {
        var id = AddInsurance();

        _store.ChangeAmount(id, Yearly(700m, March1), null, Sam);
        _store.ChangeAmount(id, Yearly(650m, March1), null, Sam);

        var line = Assert.Single(_store.Lines());
        Assert.Equal([600m, 700m, 650m], line.Versions.Select(version => version.Amount));
        Assert.Equal(650m, line.On(March1)!.Amount);
        Assert.Equal([700m, 650m], _store.Changes().TakeLast(2).Select(change => change.New!.Amount!.Value));
        Assert.Equal(700m, _store.Changes()[^1].Old!.Amount);
    }

    [Fact]
    public void Every_write_leaves_one_change_with_who_when_old_and_new()
    {
        var id = AddInsurance();
        Assert.Single(_store.Changes());
        _clock.Now = _clock.Now.AddDays(1);

        _store.ChangeAmount(id, Yearly(660m, March1), "new policy", Kim);
        Assert.Equal(2, _store.Changes().Count);
        _store.Rename(id, "Home", "Home insurance", "Contents", Sam);
        Assert.Equal(3, _store.Changes().Count);
        _store.StopLine(id, July1, Sam);
        Assert.Equal(4, _store.Changes().Count);
        _store.AddIncome(new Income("first", 3000m, null), Sam);
        Assert.Equal(5, _store.Changes().Count);
        _store.AddIncome(new Income("first", 3100.50m, March1), Kim);

        var later = new DateTimeOffset(2027, 1, 5, 10, 30, 0, TimeSpan.Zero);
        Assert.Equal(
            [
                new Change(1, later.AddDays(-1), Sam, ChangeKind.LineAdded, id, null,
                    new ChangeValue("joint", "House", "Insurance", null, 600m, Rhythm.Yearly), null),
                new Change(2, later, Kim, ChangeKind.AmountChanged, id,
                    new ChangeValue(Amount: 600m, Rhythm: Rhythm.Yearly),
                    new ChangeValue(Amount: 660m, Rhythm: Rhythm.Yearly, From: March1), "new policy"),
                new Change(3, later, Sam, ChangeKind.LineRenamed, id,
                    new ChangeValue(Group: "House", Name: "Insurance"),
                    new ChangeValue(Group: "Home", Name: "Home insurance", Part: "Contents"), null),
                new Change(4, later, Sam, ChangeKind.LineStopped, id, null, new ChangeValue(From: July1), null),
                new Change(5, later, Sam, ChangeKind.IncomeAdded, null, null,
                    new ChangeValue(Owner: "first", Amount: 3000m), null),
                new Change(6, later, Kim, ChangeKind.IncomeAdded, null,
                    new ChangeValue(Owner: "first", Amount: 3000m),
                    new ChangeValue(Owner: "first", Amount: 3100.50m, From: March1), null),
            ],
            _store.Changes());
    }

    [Fact]
    public void A_renamed_and_stopped_line_shows_both()
    {
        var id = AddInsurance();

        _store.Rename(id, "Home", "Home insurance", "Contents", Sam);
        _store.StopLine(id, July1, Sam);

        var line = Assert.Single(_store.Lines());
        Assert.Equal(("Home", "Home insurance", "Contents", July1), (line.Group, line.Name, line.Part, line.StoppedFrom));
        Assert.Null(line.On(July1));
    }

    [Fact]
    public void Taking_back_a_stop_keeps_both_changes_and_undo_stops_on_the_same_date()
    {
        var id = AddInsurance();
        _store.StopLine(id, July1, Sam);
        var added = _store.LastLineAddedOrStopped();

        var kept = _store.KeepLine(id, March1, Kim, added);

        Assert.Null(Assert.Single(_store.Lines()).StoppedFrom);
        Assert.Equal(kept, _store.LastLineAddedOrStopped());
        var change = _store.Changes()[^1];
        Assert.Equal((ChangeKind.LineKept, Kim, July1, _clock.Now), (change.Kind, change.UserId, change.Old!.From, change.At));

        _store.StopAgain(kept, Sam);

        Assert.Equal(July1, Assert.Single(_store.Lines()).StoppedFrom);
        Assert.Equal(
            [ChangeKind.LineAdded, ChangeKind.LineStopped, ChangeKind.LineKept, ChangeKind.LineStopped],
            _store.Changes().Select(entry => entry.Kind));
        Assert.Throws<ChangedMeanwhileException>(() => _store.StopAgain(kept, Sam));
    }

    [Theory]
    [InlineData("insurance", null, null, true)]
    [InlineData("Insurance", "Other", null, true)]
    [InlineData("Insurance", "Contents", null, false)]
    [InlineData("Insurance", null, "2027-03-01", false)]
    [InlineData("Insurance", null, "2027-03-02", true)]
    public void A_stop_is_not_taken_back_when_another_line_took_its_place(
        string name, string? part, string? otherStop, bool refused)
    {
        var id = AddInsurance();
        _store.StopLine(id, July1, Sam);
        var other = _store.AddLine(new NewLine("joint", "House", name, part, LineKind.Bill, Yearly(700m, null)), Sam);
        if (otherStop is not null)
            _store.StopLine(other, DateOnly.Parse(otherStop, CultureInfo.InvariantCulture), Sam);
        var seen = _store.Changes().Last(change => change.LineId == id).Id;
        var changes = _store.Changes().Count;

        var thrown = Record.Exception(() => _store.KeepLine(id, March1, Sam, seen));

        Assert.Equal(refused, thrown is LineTakenException { Line.Id: var taken } && taken == other);
        Assert.Equal(refused ? changes : changes + 1, _store.Changes().Count);
        Assert.Equal(refused ? July1 : null, _store.Lines().Single(line => line.Id == id).StoppedFrom);
    }

    [Fact]
    public void Incomes_are_kept_in_the_order_they_were_entered()
    {
        _store.AddIncome(new Income("first", 3000m, null), Sam);
        _store.AddIncome(new Income("first", 3100.50m, March1), Sam);

        Assert.Equal([new Income("first", 3000m, null), new Income("first", 3100.50m, March1)], _store.Incomes());
    }

    [Theory]
    [InlineData("UPDATE amount_version SET cents = 1")]
    [InlineData("DELETE FROM amount_version")]
    [InlineData("INSERT OR REPLACE INTO amount_version VALUES (1, 1, 1, 12, 0, NULL)")]
    [InlineData("UPDATE budget_change SET user_id = 'x'")]
    [InlineData("DELETE FROM budget_change")]
    [InlineData("INSERT OR REPLACE INTO budget_change(id, at, user_id, kind) VALUES (1, 'x', 'x', 'x')")]
    public void The_history_tables_refuse_an_update_and_a_delete(string sql)
    {
        AddInsurance();
        var lines = _store.Lines().Single().Versions;
        var changes = _store.Changes();

        var error = Assert.Throws<SqliteException>(() => Execute(sql));

        Assert.Contains("is history", error.Message);
        Assert.Equal(lines, _store.Lines().Single().Versions);
        Assert.Equal(changes, _store.Changes());
    }

    [Fact]
    public void An_error_between_the_two_writes_leaves_neither()
    {
        var id = AddInsurance();
        _store.AddIncome(new Income("first", 3000m, null), Sam);
        Execute("CREATE TRIGGER broken BEFORE INSERT ON budget_change BEGIN SELECT RAISE(ABORT, 'broken'); END");
        Action[] writes =
        [
            () => AddInsurance(),
            () => _store.ChangeAmount(id, Yearly(660m, March1), null, Sam),
            () => _store.StopLine(id, July1, Sam),
            () => _store.Rename(id, "Home", "Other", null, Sam),
            () => _store.AddIncome(new Income("first", 3100m, March1), Sam),
        ];

        Assert.All(writes, write => Assert.Contains("broken", Assert.Throws<SqliteException>(write).Message));

        var line = Assert.Single(_store.Lines());
        Assert.Equal(("House", "Insurance", null), (line.Group, line.Name, line.StoppedFrom));
        Assert.Equal([Yearly(600m, null)], line.Versions);
        Assert.Single(_store.Incomes());
        Assert.Equal(2, _store.Changes().Count);
    }

    [Fact]
    public void Half_a_cent_is_refused_and_nothing_is_written()
    {
        var id = AddInsurance();
        Action[] writes =
        [
            () => _store.AddLine(new NewLine("joint", "House", "Water", null, LineKind.Bill, Yearly(0.005m, null)), Sam),
            () => _store.ChangeAmount(id, Yearly(0.005m, March1), null, Sam),
            () => _store.AddIncome(new Income("first", 0.005m, null), Sam),
        ];

        Assert.All(writes, write => Assert.StartsWith(
            "€ 0.005 is not a whole number of cents.", Assert.Throws<ArgumentException>(write).Message));

        Assert.Equal([Yearly(600m, null)], Assert.Single(_store.Lines()).Versions);
        Assert.Empty(_store.Incomes());
        Assert.Single(_store.Changes());
    }

    [Fact]
    public void A_line_that_does_not_exist_is_named()
    {
        Action[] writes =
        [
            () => _store.ChangeAmount(9, Yearly(1m, null), null, Sam),
            () => _store.StopLine(9, July1, Sam),
            () => _store.Rename(9, "Home", "Other", null, Sam),
        ];

        Assert.All(writes, write => Assert.StartsWith(
            "There is no budget line 9.", Assert.Throws<ArgumentException>(write).Message));
        Assert.Empty(_store.Changes());
    }

    [Fact]
    public void An_amount_that_would_start_after_the_stop_is_refused()
    {
        var id = AddInsurance();
        _store.StopLine(id, July1, Sam);

        var error = Assert.Throws<InvalidOperationException>(() => _store.ChangeAmount(id, Yearly(660m, July1), null, Sam));

        Assert.Equal($"Budget line {id} is stopped from 2027-07-01. A new amount must start before that date.", error.Message);
        Assert.Equal(2, _store.Changes().Count);
        _store.ChangeAmount(id, Yearly(660m, March1), null, Sam);
        Assert.Equal(3, _store.Changes().Count);
    }

    [Fact]
    public void A_write_after_somebody_else_wrote_is_refused_and_nothing_is_written()
    {
        var id = AddInsurance();
        _store.AddIncome(new Income("first", 3000m, null), Sam);
        var seenLine = _store.Changes()[0].Id;
        var seenIncome = _store.Changes()[^1].Id;
        _store.ChangeAmount(id, Yearly(660m, March1), null, Kim);
        _store.AddIncome(new Income("first", 3100m, March1), Kim);
        var changes = _store.Changes();
        Action[] writes =
        [
            () => _store.ChangeLine(id, "Home", "Other", null, Yearly(700m, July1), null, Sam, seenLine),
            () => _store.StopLine(id, July1, Sam, seen: seenLine),
            () => _store.AddIncome(new Income("first", 3200m, July1), Sam, seen: seenIncome),
        ];

        Assert.All(writes, write => Assert.Throws<ChangedMeanwhileException>(write));

        var line = Assert.Single(_store.Lines());
        Assert.Equal(("House", "Insurance", null), (line.Group, line.Name, line.StoppedFrom));
        Assert.Equal([Yearly(600m, null), Yearly(660m, March1)], line.Versions);
        Assert.Equal(2, _store.Incomes().Count);
        Assert.Equal(changes, _store.Changes());
    }

    [Fact]
    public void The_same_line_sent_twice_by_one_person_is_added_once()
    {
        var line = new NewLine("joint", "House", "Water", null, LineKind.Bill, Yearly(120m, March1));

        var first = _store.AddLine(line, Sam, seen: 0);
        var second = _store.AddLine(line, Sam, seen: 0);

        Assert.Equal(first, second);
        Assert.Single(_store.Lines());
        Assert.Single(_store.Changes());
        _store.AddLine(line with { Name = "Gas" }, Sam, seen: 0);
        _store.AddLine(line, Kim, seen: 0);
        _store.AddLine(line, Sam, seen: _store.Changes()[^1].Id);
        Assert.Equal(4, _store.Lines().Count);
    }

    [Fact]
    public void Two_amounts_are_saved_together_or_not_at_all()
    {
        var first = AddInsurance();
        var stopped = AddInsurance();
        _store.StopLine(stopped, March1, Sam);
        var changes = _store.Changes();

        Assert.Throws<InvalidOperationException>(() =>
            _store.ChangeAmounts([first, stopped], [], Yearly(660m, March1), Sam, changes[^1].Id));
        var stale = Assert.Throws<ChangedMeanwhileException>(() =>
            _store.ChangeAmounts([first, stopped], [], Yearly(660m, new DateOnly(2027, 1, 1)), Sam, changes[^2].Id));

        Assert.Equal(stopped, stale.LineId);
        Assert.Equal(changes, _store.Changes());
        Assert.All(_store.Lines(), line => Assert.Single(line.Versions));
        Assert.Empty(_store.ChangedTogether());
    }

    [Fact]
    public void Each_line_gets_its_own_amount_in_one_transaction_or_none_does()
    {
        var first = AddInsurance();
        var second = AddInsurance();
        var seen = _store.Changes()[^1].Id;
        var writes = 0;
        _store.Written += () => writes++;

        _store.ChangeEach([new NewAmount(first, Yearly(660m, March1)), new NewAmount(second, Yearly(720m, March1))], Sam, seen);
        var changes = _store.Changes();
        var stale = Assert.Throws<ChangedMeanwhileException>(() => _store.ChangeEach(
            [new NewAmount(first, Yearly(670m, July1)), new NewAmount(second, Yearly(730m, July1))], Sam, changes[^2].Id));

        Assert.Equal(1, writes);
        Assert.Equal(second, stale.LineId);
        Assert.Equal(changes, _store.Changes());
        Assert.Equal([660m, 720m], _store.Lines().Select(line => line.On(July1)!.Amount));
        Assert.Empty(_store.ChangedTogether());
    }

    [Fact]
    public void Two_calculations_from_two_dates_each_give_their_own_one()
    {
        var line = AddInsurance();

        _store.UseCalculation(line, PerMonth(201.50m), Rhythm.Monthly, March1, Sam);
        _store.UseCalculation(line, PerMonth(193m), Rhythm.Monthly, July1, Sam);

        Assert.Null(_store.CalculationOf(line, March1.AddDays(-1)));
        Assert.Equal(201.50m, Price(_store.CalculationOf(line, July1.AddDays(-1))));
        Assert.Equal(193m, Price(_store.CalculationOf(line, July1)));
        Assert.Equal(193m, Assert.Single(_store.Lines()).On(July1)!.Amount);
        var change = _store.Changes()[^1];
        Assert.Equal((ChangeKind.AmountChanged, true, 201.50m, 193m),
            (change.Kind, change.Calculated, change.Old!.Amount, change.New!.Amount));
        Assert.Equal(3, _store.Changes().Count);
    }

    [Fact]
    public void A_calculation_made_on_a_line_that_changed_meanwhile_is_not_saved()
    {
        var line = AddInsurance();
        var seen = _store.Changes()[^1].Id;
        _store.ChangeAmount(line, Yearly(660m, March1), null, Kim);
        var changes = _store.Changes();

        Assert.Throws<ChangedMeanwhileException>(
            () => _store.UseCalculation(line, PerMonth(193m), Rhythm.Monthly, July1, Sam, seen));

        Assert.Equal([Yearly(600m, null), Yearly(660m, March1)], Assert.Single(_store.Lines()).Versions);
        Assert.Empty(_store.CalculationsOf(line));
        Assert.Equal(changes, _store.Changes());
    }

    [Fact]
    public void A_calculation_is_read_back_as_it_was_made()
    {
        var line = AddInsurance();
        var made = new Calculation(
            [new CalcRow("Driving", "Fuel", "per litre", CalcKind.Distance, 1.95432m, null, "km", 18m, "Kilometres a year")],
            new Dictionary<string, decimal> { ["Kilometres a year"] = 5000m });

        _store.UseCalculation(line, made, Rhythm.Monthly, March1, Sam);

        var kept = Assert.IsType<Calculation>(_store.CalculationOf(line, March1));
        Assert.Equal(made.Rows, kept.Rows);
        Assert.Equal(made.Shared, kept.Shared);
    }

    [Fact]
    public void An_amount_by_hand_has_no_calculation_and_the_last_one_can_still_be_opened()
    {
        var line = AddInsurance();
        _store.UseCalculation(line, PerMonth(193m), Rhythm.Monthly, March1, Sam);

        _store.ChangeAmount(line, new AmountVersion(200m, Rhythm.Monthly, July1), null, Sam);

        Assert.Null(_store.CalculationOf(line, July1));
        Assert.Equal(193m, Price(_store.CalculationOf(line, July1.AddDays(-1))));
        Assert.Equal(193m, Price(_store.LastCalculationOf(line)));
        Assert.False(_store.Changes()[^1].Calculated);
    }

    [Fact]
    public void A_missing_number_in_a_row_leaves_the_old_amount()
    {
        var line = AddInsurance();
        var missing = new Calculation(
            [new CalcRow("Gas", "Used", null, CalcKind.Usage, 1.21m, null, "m³", null, null)],
            new Dictionary<string, decimal>());

        Assert.Throws<InvalidOperationException>(() => _store.UseCalculation(line, missing, Rhythm.Monthly, March1, Sam));

        Assert.Equal(600m, Assert.Single(_store.Lines()).On(March1)!.Amount);
        Assert.Single(_store.Changes());
    }

    [Fact]
    public void An_amount_is_not_saved_when_its_calculation_cannot_be_saved()
    {
        var line = AddInsurance();
        Run("CREATE TRIGGER refuse BEFORE INSERT ON calculation BEGIN SELECT RAISE(ABORT, 'full'); END");
        var written = 0;
        _store.Written += () => written++;

        Assert.Throws<SqliteException>(() => _store.UseCalculation(line, PerMonth(193m), Rhythm.Monthly, March1, Sam));

        Assert.Equal(600m, Assert.Single(_store.Lines()).On(March1)!.Amount);
        Assert.Single(_store.Changes());
        Assert.Equal(0, written);
    }

    [Fact]
    public void Undo_takes_the_calculation_with_the_amount_and_undo_of_that_gives_both_back()
    {
        var line = AddInsurance();
        var made = _store.UseCalculation(line, PerMonth(193m), Rhythm.Monthly, March1, Sam);

        var undone = _store.Undo([made], Sam);

        Assert.Null(_store.CalculationOf(line, March1));
        Assert.Null(_store.LastCalculationOf(line));

        _store.Undo(undone, Sam);

        Assert.Equal(193m, Price(_store.CalculationOf(line, March1)));
    }

    [Theory]
    [InlineData("package", 1, "{}")]
    [InlineData("calculation", 2, "{}")]
    [InlineData("calculation", 1, "{broken")]
    public void Details_that_cannot_be_opened_are_kept_and_the_amount_stays(string type, int version, string data)
    {
        var line = AddInsurance();
        Run($"INSERT INTO calculation(version_id, type, version, data) VALUES (1, '{type}', {version}, '{data}')");

        Assert.Equal(new UnknownDetail(type, version, data), _store.CalculationOf(line, March1));
        Assert.Equal(600m, Assert.Single(_store.Lines()).On(March1)!.Amount);
    }

    [Fact]
    public void A_calculation_is_never_changed()
    {
        var line = AddInsurance();
        _store.UseCalculation(line, PerMonth(193m), Rhythm.Monthly, March1, Sam);

        Assert.Throws<SqliteException>(() => Run("UPDATE calculation SET data = '{}'"));
        Assert.Throws<SqliteException>(() => Run("DELETE FROM calculation"));
    }

    private static Calculation PerMonth(decimal price) => new(
        [new CalcRow("Costs", "Supply", null, CalcKind.PerMonth, price, null, null, null, null)],
        new Dictionary<string, decimal>());

    private static decimal Price(ILineDetail? detail) => Assert.Single(Assert.IsType<Calculation>(detail).Rows).Price!.Value;

    private void Run(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Undo_gives_the_old_amounts_back_and_keeps_the_history()
    {
        var first = AddInsurance();
        var second = AddInsurance();
        var made = _store.ChangeAmounts([first, second], [], Yearly(660m, March1), Sam, _store.Changes()[^1].Id);

        _store.Undo(made, Kim);

        Assert.All(_store.Lines(), line => Assert.Equal(600m, line.On(March1)!.Amount));
        Assert.All(_store.Changes().GroupBy(change => change.LineId), rows => Assert.Equal(3, rows.Count()));
        Assert.Throws<ChangedMeanwhileException>(() => _store.Undo(made, Kim));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_undone_date_does_not_end_a_later_save_with_an_earlier_date(bool redoneAndUndoneAgain)
    {
        var line = AddInsurance();
        var made = _store.ChangeAmounts([line], [], Yearly(660m, July1), Sam, _store.Changes()[^1].Id);
        var undone = _store.Undo(made, Sam);
        if (redoneAndUndoneAgain)
        {
            var redone = _store.Undo(undone, Sam);
            Assert.Equal(660m, Assert.Single(_store.Lines()).On(July1)!.Amount);
            _store.Undo(redone, Sam);
        }

        _store.ChangeAmount(line, Yearly(660m, March1), null, Sam);

        Assert.Equal(660m, Assert.Single(_store.Lines()).On(July1)!.Amount);
    }

    [Fact]
    public void Undo_of_a_save_on_a_date_that_already_had_an_amount_keeps_that_amount()
    {
        var line = AddInsurance();
        _store.ChangeAmount(line, Yearly(660m, March1), null, Sam);
        var made = _store.ChangeAmounts([line], [], Yearly(700m, March1), Sam, _store.Changes()[^1].Id);

        _store.Undo(made, Sam);

        Assert.Equal(660m, Assert.Single(_store.Lines()).On(March1)!.Amount);
    }

    [Fact]
    public void Undo_of_two_lines_is_refused_as_a_whole_when_one_changed_later()
    {
        var first = AddInsurance();
        var second = AddInsurance();
        var made = _store.ChangeAmounts([first, second], [], Yearly(660m, March1), Sam, _store.Changes()[^1].Id);
        _store.ChangeAmount(second, Yearly(700m, July1), null, Sam);
        var changes = _store.Changes();

        var refused = Assert.Throws<ChangedMeanwhileException>(() => _store.Undo(made, Sam));

        Assert.Equal(second, refused.LineId);
        Assert.Equal(changes, _store.Changes());
    }

    [Fact]
    public void The_last_choice_of_lines_that_change_together_is_kept()
    {
        var first = AddInsurance();
        var second = AddInsurance();
        var third = AddInsurance();
        _store.ChangeAmounts([first, second, third], [], Yearly(660m, March1), Sam, _store.Changes()[^1].Id);

        _store.ChangeAmounts([first, second], [third], Yearly(670m, March1), Sam, _store.Changes()[^1].Id);

        var ticks = _store.ChangedTogether();
        Assert.True(ticks[(second, first)]);
        Assert.False(ticks[(first, third)]);
        Assert.False(ticks[(third, second)]);
    }

    private long AddInsurance() =>
        _store.AddLine(new NewLine("joint", "House", "Insurance", null, LineKind.Bill, Yearly(600m, null)), Sam);

    private static AmountVersion Yearly(decimal amount, DateOnly? from) => new(amount, Rhythm.Yearly, from);

    private void Execute(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
