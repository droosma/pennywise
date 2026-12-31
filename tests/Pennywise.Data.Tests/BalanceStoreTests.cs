using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class BalanceStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;
    private readonly BalanceStore _store;
    private readonly long _account;

    public BalanceStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(_database, development: true);
        _account = new TransactionStore(_database).AddAccount("NL00TEST0123456789", "Lasten", AccountKind.Joint, "joint");
        _store = new BalanceStore(_database);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void The_last_balance_entered_on_a_day_counts_and_each_one_is_kept()
    {
        var day = new DateOnly(2026, 12, 29);
        Balance[] entered =
        [
            new(_account, day, 1000m, Sam),
            new(_account, day, -12.34m, Sam),
            new(_account, day.AddDays(-1), 500m, Sam),
        ];

        foreach (var balance in entered)
            _store.Add(balance);

        Assert.Equal(entered[1], _store.Last(_account));
        Assert.Equal([entered[2], entered[0], entered[1]], _store.All(_account));
    }

    [Fact]
    public void A_removed_balance_no_longer_counts_and_can_be_put_back()
    {
        var day = new DateOnly(2026, 12, 29);
        var ids = _store.AddAll([new(_account, day, 10m, Sam), new(_account, day, 20m, Sam)]);

        _store.Remove([ids[1]], Sam);

        Assert.Equal(10m, _store.Last(_account)!.Amount);
        Assert.Single(_store.Typed());
        Assert.True(_store.EverTyped(_account));

        _store.PutBack([ids[1]]);

        Assert.Equal(20m, _store.Last(_account)!.Amount);
    }

    [Theory]
    [InlineData("UPDATE balance SET cents = 0")]
    [InlineData("DELETE FROM balance")]
    [InlineData("INSERT OR REPLACE INTO balance SELECT id, account_id, date, 0, user_id, entered_at FROM balance")]
    public void A_balance_cannot_be_changed_or_removed(string sql)
    {
        _store.Add(new Balance(_account, new DateOnly(2026, 12, 29), 10m, Sam));
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void Before_anything_is_saved_the_buffer_is_250_and_nothing_else_is_known()
    {
        Assert.Equal(250m, _store.Buffer);
        Assert.Null(_store.Last(_account));
        Assert.Null(_store.BillsAccount);
        Assert.Empty(_store.ReserveStarts());
        Assert.Empty(_store.DueMonths());
    }

    [Fact]
    public void The_only_account_added_as_bills_account_is_the_bills_account()
    {
        var bills = new TransactionStore(_database).AddAccount("1000001", "Vast", AccountKind.Bills, "joint");

        Assert.Equal(bills, _store.BillsAccount);
    }

    [Fact]
    public void Saved_settings_are_read_back_and_a_stale_save_changes_nothing()
    {
        var line = new BudgetStore(_database, TimeProvider.System).AddLine(
            new NewLine("joint", "Wonen", "Ongedierte", null, LineKind.Reserve, new AmountVersion(200m, Rhythm.Yearly, null)), Sam);
        var start = new ReserveStart(new DateOnly(2026, 12, 29), 150m);

        new TransactionStore(_database).ChooseBillsAccount(_account);
        _store.Save(new PotSettings(300m, new Dictionary<long, ReserveStart> { [line] = start },
            new Dictionary<long, int?> { [line] = 3 }), 0);

        Assert.Equal((300m, _account, 1L), (_store.Buffer, _store.BillsAccount, _store.Revision));
        Assert.Equal(start, _store.ReserveStarts()[line]);
        Assert.Equal(3, _store.DueMonths()[line]);
        var empty = new PotSettings(10m, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?> { [line] = null });
        Assert.Throws<ChangedMeanwhileException>(() => _store.Save(empty, 0));
        Assert.Equal(300m, _store.Buffer);

        _store.Save(empty, 1);

        Assert.Empty(_store.DueMonths());
        Assert.Equal(start, _store.ReserveStarts()[line]);
    }
}
