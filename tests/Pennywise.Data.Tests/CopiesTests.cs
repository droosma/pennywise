using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace Pennywise.Data.Tests;

public sealed class CopiesTests : IDisposable
{
    private static readonly DateTimeOffset Monday = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;
    private readonly Copies _copies;

    public CopiesTests()
    {
        _database = new Database(_root);
        _copies = Copies.Beside(_database);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_copy_opens_as_a_database_with_the_same_rows_while_the_app_writes()
    {
        Migrator.Run(_database, development: true);
        var users = new Users(_database);
        users.Add("aad:t:a", "Robin", Monday);
        using var writer = _database.Open();
        using var transaction = writer.BeginTransaction();
        using var insert = writer.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO app_user(id, name, added_at) VALUES ('aad:t:b', 'Sam', '2027-01-04T09:00:00Z')";
        insert.ExecuteNonQuery();

        var copy = _copies.Make(Copies.Daily, Monday);

        Assert.Equal(Path.Combine(_root, "copies", "2027-01-04-daily.db"), copy);
        Assert.Equal("Robin", Scalar(copy, "SELECT group_concat(name) FROM app_user"));
        Assert.Equal("ok", Scalar(copy, "PRAGMA integrity_check"));
        transaction.Commit();
        Assert.Equal(2, users.All().Count);
    }

    [Fact]
    public void A_copy_with_the_same_name_is_replaced()
    {
        Migrator.Run(_database, development: true);
        _copies.Make(Copies.Daily, Monday);
        new Users(_database).Add("aad:t:a", "Robin", Monday);

        var copy = _copies.Make(Copies.Daily, Monday);

        Assert.Equal(1L, Scalar(copy, "SELECT count(*) FROM app_user"));
        Assert.Equal([copy], Directory.GetFiles(_copies.Folder));
    }

    [Fact]
    public void A_copies_folder_that_is_open_to_others_is_closed()
    {
        if (OperatingSystem.IsWindows())
            return;

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Migrator.Run(_database, development: true);
        Directory.CreateDirectory(_copies.Folder);
        File.SetUnixFileMode(_copies.Folder, ownerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        _copies.Make(Copies.Daily, Monday);

        Assert.Equal(ownerOnly, File.GetUnixFileMode(_copies.Folder));
    }

    [Fact]
    public void The_15th_daily_copy_removes_the_oldest_daily_one_and_no_migration_copy()
    {
        Migrator.Run(_database, development: true);
        _copies.Make("before-0001", Monday.AddDays(-30));
        File.WriteAllText(Path.Combine(_copies.Folder, "eigen-kopie.db"), "");
        for (var day = 0; day < 15; day++)
            _copies.Make(Copies.Daily, Monday.AddDays(day));

        _copies.Prune();

        var names = Names();
        Assert.Equal(16, names.Count);
        Assert.DoesNotContain("2027-01-04-daily.db", names);
        Assert.Contains("2027-01-05-daily.db", names);
        Assert.Contains("2027-01-18-daily.db", names);
        Assert.Contains("2026-12-05-before-0001.db", names);
        Assert.Contains("eigen-kopie.db", names);
    }

    [Fact]
    public void The_6th_migration_copy_removes_the_oldest_migration_one_and_no_daily_copy()
    {
        Migrator.Run(_database, development: true);
        _copies.Make(Copies.Daily, Monday.AddDays(-30));
        for (var number = 1; number <= 6; number++)
            _copies.Make($"before-000{number}", Monday);

        _copies.Prune();

        var names = Names();
        Assert.Equal(6, names.Count);
        Assert.DoesNotContain("2027-01-04-before-0001.db", names);
        Assert.Contains("2026-12-05-daily.db", names);
    }

    [Fact]
    public void A_copy_from_before_a_migration_opens_with_the_old_number()
    {
        Migrator.Run(_database, development: true);
        new Users(_database).Add("aad:t:a", "Robin", Monday);
        Migrator.Script next = new(Latest + 1, "9999_next", "CREATE TABLE later(id TEXT)");

        Migrator.Run(_database, [.. Migrator.Embedded(), next], new FakeTimeProvider(Monday));

        var copy = Path.Combine(_copies.Folder, $"2027-01-04-before-{Latest + 1:0000}.db");
        Assert.Equal((long)Latest, Scalar(copy, "SELECT max(number) FROM migration"));
        Assert.Equal(1L, Scalar(copy, "SELECT count(*) FROM app_user"));
        Assert.Equal(0L, Scalar(copy, "SELECT count(*) FROM sqlite_master WHERE name = 'later'"));
        Assert.Equal(Latest + 1L, Scalar(_database.Path, "SELECT max(number) FROM migration"));
    }

    [Fact]
    public void A_new_database_and_an_up_to_date_one_get_no_migration_copy()
    {
        Migrator.Run(_database, development: true);
        Migrator.Run(_database, development: true);

        Assert.False(Directory.Exists(_copies.Folder));
    }

    [Fact]
    public void A_migration_without_a_copy_does_not_run_and_says_why()
    {
        Migrator.Run(_database, development: true);
        File.WriteAllText(_copies.Folder, "");
        Migrator.Script next = new(Latest + 1, "9999_next", "CREATE TABLE later(id TEXT)");

        var error = Assert.Throws<InvalidOperationException>(
            () => Migrator.Run(_database, [.. Migrator.Embedded(), next]));

        Assert.Contains(_copies.Folder, error.Message);
        Assert.Contains("The database is not changed", error.Message);
        Assert.Equal((long)Latest, Scalar(_database.Path, "SELECT max(number) FROM migration"));
    }

    private static int Latest => Migrator.Embedded().Count;

    private List<string> Names() => Directory.GetFiles(_copies.Folder).Select(file => Path.GetFileName(file)).ToList();

    private static object? Scalar(string file, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
