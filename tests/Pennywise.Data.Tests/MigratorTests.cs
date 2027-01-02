using Microsoft.Data.Sqlite;

namespace Pennywise.Data.Tests;

public sealed class MigratorTests : IDisposable
{
    private readonly string _root = TemporaryFolders.Create("test");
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
        var ran = Migrator.Run(_database, development: true);

        Assert.Equal(["0001_user", "0002_budget", "0003_transactions", "0004_rules", "0005_free", "0006_person", "0007_signed_out", "0008_not_own_account", "0009_build", "0010_scenario", "0011_proposal", "0012_proposal_declined", "0013_together", "0014_amount_undo", "0015_one_bills_account", "0016_reserve_start_history", "0017_settlement", "0018_together_declined", "0019_deposit", "0020_through_joint", "0021_calculation", "0022_party_name", "0023_bill_parts", "0024_proposal_language", "0025_paid_with", "0026_account_purpose", "0027_balance_removed", "0028_statement_period", "0029_meter", "0030_joint_stays", "0031_timeline_hidden", "0032_statement_balance", "0033_person_made", "0034_card_number", "0035_saved_in", "0036_event", "0037_familiar_account"], ran);
        Assert.Equal(
            "1 0001_user,2 0002_budget,3 0003_transactions,4 0004_rules,5 0005_free,6 0006_person,7 0007_signed_out,8 0008_not_own_account,9 0009_build,10 0010_scenario,11 0011_proposal,12 0012_proposal_declined,13 0013_together,14 0014_amount_undo,15 0015_one_bills_account,16 0016_reserve_start_history,17 0017_settlement,18 0018_together_declined,19 0019_deposit,20 0020_through_joint,21 0021_calculation,22 0022_party_name,23 0023_bill_parts,24 0024_proposal_language,25 0025_paid_with,26 0026_account_purpose,27 0027_balance_removed,28 0028_statement_period,29 0029_meter,30 0030_joint_stays,31 0031_timeline_hidden,32 0032_statement_balance,33 0033_person_made,34 0034_card_number,35 0035_saved_in,36 0036_event,37 0037_familiar_account",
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

        Migrator.Run(_database, development: false);

        Assert.Equal(
            "1000001 Sam,1000002 joint,1000003 aad:t:b,1000004 aad:t:gone",
            Scalar("SELECT group_concat(number || ' ' || owner) FROM (SELECT * FROM account ORDER BY number)"));
    }

    [Fact]
    public void A_set_aside_amount_of_an_older_version_is_kept()
    {
        Migrator.Run(_database, [.. Migrator.Embedded().Where(script => script.Number < 16)]);
        Scalar(
            "INSERT INTO budget_line(id, owner, group_name, name, kind) VALUES (1, 'joint', 'Home', 'Repairs', 'Reserve'); " +
            "INSERT INTO reserve_start(line_id, date, cents) VALUES (1, '2026-05-01', 15000)");

        Migrator.Run(_database, development: false);

        Assert.Equal("1 2026-05-01 15000", Scalar("SELECT line_id || ' ' || date || ' ' || cents FROM reserve_start"));
    }

    [Fact]
    public void A_placed_payment_of_an_older_version_keeps_its_values()
    {
        Migrator.Run(_database, [.. Migrator.Embedded().Where(script => script.Number < 19)]);
        Scalar(
            "INSERT INTO account(id, number, name, kind, owner) VALUES (1, '1000001', 'A', 'Joint', 'joint'); " +
            "INSERT INTO import_file(id, name, user_id, imported_at) VALUES (1, 'one.csv', 'Sam', '2026-05-01'); " +
            "INSERT INTO bank_transaction(id, account_id, reference, date, cents, counter_account, counter_name, method, " +
            "description, import_id) VALUES (1, 1, 'T1', '2026-05-01', -15000, '1000002', 'Water', '', '', 1); " +
            "INSERT INTO settlement(id, kind, payment_id, difference_cents, user_id, settled_at) " +
            "VALUES (7, 'PaidBack', 1, 0, 'Sam', '2026-05-01'); " +
            "INSERT INTO allocation(id, transaction_id, cents, outside_reason, placed_by_user, settlement_id) " +
            "VALUES (3, 1, -15000, 'A gift', 'Sam', 7)");

        Migrator.Run(_database, development: false);

        Assert.Equal("3 1 -15000 A gift Sam 7 1", Scalar(
            "SELECT id || ' ' || transaction_id || ' ' || cents || ' ' || outside_reason || ' ' || placed_by_user || ' ' " +
            "|| settlement_id || ' ' || (line_id IS NULL AND other_account_id IS NULL AND placed_by_rule IS NULL " +
            "AND deposit_person IS NULL AND deposit_month IS NULL) FROM allocation"));
    }

    [Fact]
    public void The_personal_lines_of_an_older_version_are_asked_once_and_joint_lines_are_not()
    {
        Migrator.Run(_database, [.. Migrator.Embedded().Where(script => script.Number < 35)]);
        Scalar(
            "INSERT INTO budget_line(id, owner, group_name, name, kind, through_joint, stopped_from) VALUES " +
            "(1, 'joint', 'Home', 'Water', 'Bill', 0, NULL), (2, 'Sam', 'Looks', 'Shoes', 'Bill', 0, NULL), " +
            "(3, 'Sam', 'Looks', 'Coat', 'Reserve', 0, NULL), (4, 'Sam', 'Looks', 'Bike', 'Saving', 0, NULL), " +
            "(5, 'Sam', 'Care', 'Health', 'Bill', 1, NULL), (6, 'Sam', 'Care', 'Gym', 'Bill', 0, '2026-01-01'), " +
            "(7, 'Sam', 'Care', 'Back', 'Refund', 0, NULL)");

        Migrator.Run(_database, development: false);

        Assert.Equal("2,3,4", Scalar("SELECT group_concat(line_id) FROM (SELECT line_id FROM to_ask ORDER BY line_id)"));
    }

    [Theory]
    [InlineData(1, "1 Bills,2 Pot,3 Pot,4 Joint")]
    [InlineData(3, "1 Pot,2 Pot,3 Pot,4 Joint")]
    [InlineData(4, "1 Bills,2 Bills,3 Pot,4 Joint")]
    [InlineData(null, "1 Bills,2 Bills,3 Pot,4 Joint")]
    public void Only_the_chosen_account_stays_a_bills_account_unless_a_joint_account_or_none_is_chosen(int? chosen, string kinds)
    {
        Migrator.Run(_database, [.. Migrator.Embedded().Where(script => script.Number < 13)]);
        Scalar(
            "INSERT INTO account(id, number, name, kind, owner) VALUES (1, '1000001', 'A', 'Bills', 'joint'), " +
            "(2, '1000002', 'B', 'Bills', 'joint'), (3, '1000003', 'C', 'Pot', 'joint'), (4, '1000004', 'D', 'Joint', 'joint'); " +
            $"INSERT INTO pot_setting(id, buffer_cents, bills_account_id, revision) VALUES (1, 25000, {chosen?.ToString() ?? "NULL"}, 0)");

        Migrator.Run(_database, development: false);

        Assert.Equal(kinds, Scalar("SELECT group_concat(id || ' ' || kind) FROM (SELECT * FROM account ORDER BY id)"));
        Assert.Equal((long?)chosen, Scalar("SELECT bills_account_id FROM pot_setting") as long?);
    }

    [Theory]
    [InlineData(true, "development")]
    [InlineData(false, "release")]
    public void A_new_database_keeps_which_kind_of_build_made_it(bool development, string kind)
    {
        Migrator.Run(_database, development);

        Assert.Equal(kind, Scalar("SELECT kind FROM build"));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public void A_development_build_refuses_a_database_of_a_release_build_before_a_migration_runs(int made)
    {
        Migrator.Run(_database, [.. Migrator.Embedded().Where(script => script.Number <= made)]);

        var error = Assert.Throws<InvalidOperationException>(() => Migrator.Run(_database, development: true));

        Assert.Contains("release build", error.Message);
        Assert.Contains("Choose another folder", error.Message);
        Assert.Equal((long)made, Scalar("SELECT count(*) FROM migration"));
        Assert.False(Directory.Exists(Copies.Beside(_database).Folder));
    }

    [Fact]
    public void A_release_build_takes_over_a_database_of_a_development_build()
    {
        Migrator.Run(_database, development: true);

        Migrator.Run(_database, development: false);

        Assert.Equal("release", Scalar("SELECT kind FROM build"));
        Assert.Throws<InvalidOperationException>(() => Migrator.Run(_database, development: true));
    }

    [Fact]
    public void A_second_run_does_nothing()
    {
        Migrator.Run(_database, development: true);
        var appliedAt = Scalar("SELECT applied_at FROM migration");

        Assert.Empty(Migrator.Run(_database, development: true));
        Assert.Equal((long)Migrator.Embedded().Count, Scalar("SELECT count(*) FROM migration"));
        Assert.Equal(appliedAt, Scalar("SELECT applied_at FROM migration"));
    }

    [Fact]
    public void A_script_that_another_process_ran_in_the_meantime_is_skipped()
    {
        Migrator.Run(_database, development: true);
        using var connection = _database.Open();

        var ran = Migrator.Apply(connection, Migrator.Embedded()[0]);

        Assert.False(ran);
        Assert.Equal((long)Migrator.Embedded().Count, Scalar("SELECT count(*) FROM migration"));
    }

    [Fact]
    public void A_script_that_fails_halfway_leaves_the_database_at_the_previous_number()
    {
        Migrator.Run(_database, development: true);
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

        var error = Assert.Throws<InvalidOperationException>(() => Migrator.Run(_database, development: false));

        Assert.Contains("is at migration 9999", error.Message);
        Assert.Contains("Start a newer version of Pennywise", error.Message);
        Assert.Equal(before, File.ReadAllBytes(_database.Path));
    }

    [Fact]
    public void No_two_embedded_migrations_have_the_same_number()
    {
        var doubled = Migrator.Embedded()
            .GroupBy(script => script.Number)
            .Where(same => same.Count() > 1)
            .Select(same => $"{string.Join(" and ", same.Select(script => $"{script.Name}.sql"))} have the same number.")
            .ToList();

        Assert.True(doubled.Count == 0, string.Join(' ', doubled));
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

        Migrator.Run(_database, development: true);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(_database.Path)!));
    }

    private static int Latest => Migrator.Embedded().Max(script => script.Number);

    private object? Scalar(string sql)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private object? Schema() => Scalar("SELECT group_concat(sql, ';') FROM sqlite_master");
}
