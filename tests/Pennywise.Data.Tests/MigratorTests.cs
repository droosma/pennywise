using Microsoft.Data.Sqlite;

namespace Pennywise.Data.Tests;

public sealed class MigratorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;

    public MigratorTests() => _database = new Database(Path.Combine(_root, "data"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void An_empty_folder_gives_a_database_with_every_migration()
    {
        var ran = Migrator.Run(_database);

        Assert.Equal(["0001_user", "0002_budget", "0003_transactions", "0004_rules", "0005_free", "0006_person", "0007_signed_out", "0008_not_own_account"], ran);
        Assert.Equal(
            "1 0001_user,2 0002_budget,3 0003_transactions,4 0004_rules,5 0005_free,6 0006_person,7 0007_signed_out,8 0008_not_own_account",
            Scalar("SELECT group_concat(number || ' ' || name) FROM migration"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM app_user"));
    }

    [Fact]
    public void An_account_with_a_sign_in_id_as_owner_is_kept_and_gets_the_name_of_that_user()
    {
        Migrator.Run(_database, [.. Migrator.Embedded().Where(script => script.Number < 6)]);
        Scalar(
            "INSERT INTO app_user(id, name, added_at) VALUES ('aad:t:a', 'Sam', '2027-01-01'), ('aad:t:b', '', '2027-01-01'); " +
            "INSERT INTO account(number, name, kind, owner) VALUES ('1000001', 'Eigen', 'Personal', 'aad:t:a'), " +
            "('1000002', 'Samen', 'Joint', 'joint'), ('1000003', 'Naamloos', 'Personal', 'aad:t:b'), " +
            "('1000004', 'Weg', 'Personal', 'aad:t:gone')");

        Migrator.Run(_database);

        Assert.Equal(
            "1000001 Sam,1000002 joint,1000003 aad:t:b,1000004 aad:t:gone",
            Scalar("SELECT group_concat(number || ' ' || owner) FROM (SELECT * FROM account ORDER BY number)"));
    }

    [Fact]
    public void A_second_run_does_nothing()
    {
        Migrator.Run(_database);
        var appliedAt = Scalar("SELECT applied_at FROM migration");

        Assert.Empty(Migrator.Run(_database));
        Assert.Equal((long)Latest, Scalar("SELECT count(*) FROM migration"));
        Assert.Equal(appliedAt, Scalar("SELECT applied_at FROM migration"));
    }

    [Fact]
    public void A_script_that_another_process_ran_in_the_meantime_is_skipped()
    {
        Migrator.Run(_database);
        using var connection = _database.Open();

        var ran = Migrator.Apply(connection, Migrator.Embedded()[0]);

        Assert.False(ran);
        Assert.Equal((long)Latest, Scalar("SELECT count(*) FROM migration"));
    }

    [Fact]
    public void A_script_that_fails_halfway_leaves_the_database_at_the_previous_number()
    {
        Migrator.Run(_database);
        var schema = Schema();
        Migrator.Script broken = new(Latest + 1, "9999_broken",
            "CREATE TABLE half(id TEXT); INSERT INTO app_user VALUES ('aad:t:o', 'Sam', '2026-01-01', NULL); INSERT INTO nowhere VALUES (1);");

        var error = Assert.Throws<InvalidOperationException>(
            () => Migrator.Run(_database, [.. Migrator.Embedded(), broken]));

        Assert.Contains("9999_broken", error.Message);
        Assert.Equal(schema, Schema());
        Assert.Equal((long)Latest, Scalar("SELECT max(number) FROM migration"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM app_user"));
    }

    [Fact]
    public void A_first_script_that_fails_leaves_an_empty_database()
    {
        Migrator.Script broken = new(1, "0001_broken", "CREATE TABLE half(id TEXT); nonsense;");

        Assert.Throws<InvalidOperationException>(() => Migrator.Run(_database, [broken]));

        Assert.Equal(0L, Scalar("SELECT count(*) FROM sqlite_master"));
    }

    [Fact]
    public void A_database_from_a_newer_version_is_refused_and_not_changed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_database.Path)!);
        using (var newer = new SqliteConnection($"Data Source={_database.Path};Pooling=False"))
        {
            newer.Open();
            using var command = newer.CreateCommand();
            command.CommandText =
                "CREATE TABLE migration(number INTEGER PRIMARY KEY, name TEXT, applied_at TEXT); " +
                "INSERT INTO migration VALUES (9999, '9999_later', '2027-01-01T00:00:00Z');";
            command.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(_database.Path);

        var error = Assert.Throws<InvalidOperationException>(() => Migrator.Run(_database));

        Assert.Contains("is at migration 9999", error.Message);
        Assert.Contains("Start a newer version of Pennywise", error.Message);
        Assert.Equal(before, File.ReadAllBytes(_database.Path));
    }

    [Fact]
    public void The_embedded_scripts_are_numbered_from_1_without_doubles_or_gaps()
    {
        var numbers = Migrator.Embedded().Select(script => script.Number).ToList();

        Assert.NotEmpty(numbers);
        Assert.Equal(Enumerable.Range(1, numbers.Count), numbers);
    }

    [Fact]
    public void A_connection_has_foreign_keys_wal_and_a_busy_timeout()
    {
        Assert.Equal(1L, Scalar("PRAGMA foreign_keys"));
        Assert.Equal("wal", Scalar("PRAGMA journal_mode"));
        Assert.Equal(5000L, Scalar("PRAGMA busy_timeout"));
        Assert.Equal(Path.Combine(_root, "data", "pennywise.db"), _database.Path);
    }

    [Fact]
    public void The_data_folder_is_made_for_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
            return;

        Migrator.Run(_database);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(_database.Path)!));
    }

    private static int Latest => Migrator.Embedded().Count;

    private object? Scalar(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private object? Schema() => Scalar("SELECT group_concat(sql, ';') FROM sqlite_master");
}
