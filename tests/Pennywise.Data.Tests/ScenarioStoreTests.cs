using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class ScenarioStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";
    private const string Kim = "aad:t:kim";
    private static readonly DateOnly January = new(2027, 1, 1);
    private static readonly DateOnly March = new(2027, 3, 1);
    private static readonly DateOnly June = new(2027, 6, 1);

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;
    private readonly ScenarioStore _store;
    private readonly long _line;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));

    public ScenarioStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(_database, development: true);
        var budget = new BudgetStore(_database, TimeProvider.System);
        _line = budget.AddLine(
            new NewLine("joint", "House", "Water", null, LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null)), Sam);
        budget.AddIncome(new Income("Sam", 3000m, null), Sam);
        _store = new ScenarioStore(_database, _time);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_new_scenario_starts_with_the_real_incomes_as_open_periods()
    {
        var budget = new BudgetStore(_database, TimeProvider.System);
        budget.AddIncome(new Income("Sam", 3100.50m, January), Sam);
        budget.AddIncome(new Income("Sam", 3200m, June), Sam);
        budget.AddIncome(new Income("Kim", 2000m, June), Sam);
        budget.AddIncome(new Income("Kim", 2500m, June.AddMonths(3)), Sam);

        var id = Unchanged(() => _store.Add("Less work", March, Sam));

        var scenario = Assert.Single(_store.All());
        Assert.Equal((id, "Less work", March, new Savings(0m, 0m)),
            (scenario.Id, scenario.Name, scenario.Start, scenario.Savings));
        Assert.Equal(
            [new IncomePeriod("Sam", "Income", 3100.50m, March, null), new IncomePeriod("Kim", "Income", 2000m, June, null)],
            scenario.Incomes);
        Assert.Empty(scenario.OneOffs);
        Assert.Empty(scenario.Cuts);
    }

    [Fact]
    public void A_saved_scenario_is_read_back_and_replaces_the_old_parts()
    {
        var id = _store.Add("First", January, Sam);
        _store.Save(Filled(id, "First"), Sam);
        var changed = new Scenario(id, "Second", March, new Savings(900m, 100m),
            [new IncomePeriod("Sam", "Benefit", 1500m, March, June)], [], [new Cut(_line, CutKind.Stops, null, June)]);

        Unchanged(() => _store.Save(changed, Kim));

        Same(changed, Assert.Single(_store.All()));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM scenario_income"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM scenario_one_off"));
    }

    [Fact]
    public void Add_copy_and_save_record_who_saved_the_scenario_and_when()
    {
        var id = _store.Add("Original", January, Sam);
        Assert.Equal((Sam, "2026-12-30T09:00:00Z"), SavedBy(id));

        _time.Advance(TimeSpan.FromHours(1));
        var copy = _store.Copy(id, "Copy", Kim);
        Assert.Equal((Kim, "2026-12-30T10:00:00Z"), SavedBy(copy));
        Assert.Equal((Sam, "2026-12-30T09:00:00Z"), SavedBy(id));

        _time.Advance(TimeSpan.FromHours(1));
        _store.Save(Filled(id, "Original"), Kim);
        Assert.Equal((Kim, "2026-12-30T11:00:00Z"), SavedBy(id));
        Assert.Equal((Kim, "2026-12-30T10:00:00Z"), SavedBy(copy));
    }

    [Fact]
    public void A_copy_does_not_change_with_the_original()
    {
        var id = _store.Add("Original", January, Sam);
        _store.Save(Filled(id, "Original"), Sam);

        var copy = Unchanged(() => _store.Copy(id, "Copy", Kim));
        _store.Save(new Scenario(id, "Original", June, new Savings(1m, 0m), [], [], []), Sam);

        Same(Filled(copy, "Copy"), _store.All().Single(scenario => scenario.Id == copy));

        _store.Remove(id);
        Same(Filled(copy, "Copy"), Assert.Single(_store.All()));
    }

    [Fact]
    public void A_removed_scenario_leaves_no_rows_behind()
    {
        var id = _store.Add("Gone", January, Sam);
        _store.Save(Filled(id, "Gone"), Sam);

        Unchanged(() => _store.Remove(id));

        Unchanged(() => Assert.Empty(_store.All()));
        foreach (var table in new[] { "scenario", "scenario_income", "scenario_one_off", "scenario_cut" })
            Assert.Equal(0L, Scalar($"SELECT count(*) FROM {table}"));
    }

    [Fact]
    public void Two_scenarios_with_one_name_are_refused()
    {
        var first = _store.Add("Sabbatical", January, Sam);
        var second = _store.Add("Other", January, Sam);
        var before = _store.All();

        Action[] writes =
        [
            () => _store.Add("Sabbatical", January, Sam),
            () => _store.Copy(second, "sabbatical", Sam),
            () => _store.Save(Filled(second, "Sabbatical"), Sam),
        ];

        foreach (var write in writes)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Unchanged(write));
            Assert.Contains("There is already a scenario named", error.Message);
        }

        Assert.Equal(before.Select(scenario => scenario.Name), _store.All().Select(scenario => scenario.Name));
        _store.Save(Filled(first, "SABBATICAL"), Sam);
    }

    [Fact]
    public void Names_that_differ_only_in_the_case_of_an_accented_letter_are_refused()
    {
        _store.Add("Één jaar vrij", January, Sam);

        var error = Assert.Throws<InvalidOperationException>(() => _store.Add("één jaar vrij", January, Sam));

        Assert.Equal("There is already a scenario named “één jaar vrij”. Choose another name.", error.Message);
        Assert.Single(_store.All());
    }

    [Fact]
    public void A_scenario_that_is_gone_cannot_be_saved_or_copied()
    {
        foreach (Action write in new Action[] { () => _store.Save(Filled(99, "Gone"), Sam), () => _store.Copy(99, "Copy", Sam) })
        {
            var error = Assert.Throws<InvalidOperationException>(write);
            Assert.Equal("This scenario does not exist any more.", error.Message);
        }

        Assert.Empty(_store.All());
    }

    [Fact]
    public void An_error_halfway_leaves_the_old_scenario_whole()
    {
        var id = _store.Add("Whole", January, Sam);
        _store.Save(Filled(id, "Whole"), Sam);
        var broken = Filled(id, "Broken") with
        {
            Savings = new Savings(5m, 0m),
            OneOffs = [],
            Cuts = [new Cut(_line, CutKind.Cheaper, 1.005m, March)],
        };

        Assert.Throws<ArgumentException>(() => Unchanged(() => _store.Save(broken, Sam)));

        Same(Filled(id, "Whole"), Assert.Single(_store.All()));
    }

    private Scenario Filled(long id, string name) => new(id, name, January, new Savings(12000.50m, 2000m),
        [
            new IncomePeriod("Sam", "Salary", 3000m, January, March),
            new IncomePeriod("Sam", "Benefit", 2100.25m, June, null),
        ],
        [new OneOff("Severance", 5000m, March), new OneOff("Roof", -1500m, June)],
        [new Cut(_line, CutKind.Cheaper, 12.50m, March)]);

    private static void Same(Scenario expected, Scenario actual)
    {
        Assert.Equal((expected.Id, expected.Name, expected.Start, expected.Savings),
            (actual.Id, actual.Name, actual.Start, actual.Savings));
        Assert.Equal(expected.Incomes, actual.Incomes);
        Assert.Equal(expected.OneOffs, actual.OneOffs);
        Assert.Equal(expected.Cuts, actual.Cuts);
    }

    private void Unchanged(Action write) => Unchanged(() =>
    {
        write();
        return 0L;
    });

    private long Unchanged(Func<long> write)
    {
        var before = BudgetRows();
        try
        {
            return write();
        }
        finally
        {
            Assert.Equal(before, BudgetRows());
        }
    }

    private List<string> BudgetRows()
    {
        using var connection = _database.Open();
        var rows = new List<string>();
        foreach (var table in new[] { "budget_line", "amount_version", "income", "budget_change" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add($"{table}|{string.Join('|', values)}");
            }
        }

        return rows;
    }

    private (string User, string At) SavedBy(long id)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT user_id, saved_at FROM scenario WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetString(0), reader.GetString(1));
    }

    private object? Scalar(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
