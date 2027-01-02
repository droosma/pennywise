using System.Globalization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record PotSettings(
    decimal? Buffer,
    IReadOnlyDictionary<long, ReserveStart> ReserveStarts,
    IReadOnlyDictionary<long, int?> DueMonths);

public sealed record TypedBalance(long Id, Balance Balance, DateTimeOffset EnteredAt);

public sealed record PotChange(
    IReadOnlyDictionary<long, (ReserveStart Saved, ReserveStart? Before)> ReserveStarts,
    IReadOnlyDictionary<long, (int? Saved, int? Before)> DueMonths);

public sealed class BalanceStore(Database database)
{
    internal const decimal DefaultBuffer = 250m;

    public event Action? Written;

    public void Add(Balance balance) => AddAll([balance]);

    public IReadOnlyList<long> AddAll(IReadOnlyList<Balance> balances)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var ids = balances.Select(balance => Insert(connection, transaction,
            "INSERT INTO balance(account_id, date, cents, user_id, entered_at) " +
            "VALUES ($account, $date, $cents, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
            ("$account", balance.AccountId), ("$date", Text(balance.Date)), ("$cents", Cents(balance.Amount)),
            ("$user", balance.UserId))).ToList();
        transaction.Commit();
        return ids;
    }

    public void Remove(IReadOnlyList<long> ids, string userId)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
            Execute(connection, transaction,
                "INSERT OR IGNORE INTO balance_removed(balance_id, user_id, removed_at) " +
                "SELECT id, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now') FROM balance WHERE id = $id",
                ("$id", id), ("$user", userId));
        transaction.Commit();
    }

    public void PutBack(IReadOnlyList<long> ids)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
            Execute(connection, transaction, "DELETE FROM balance_removed WHERE balance_id = $id", ("$id", id));
        transaction.Commit();
    }

    public Balance? Last(long accountId) => All(accountId).LastOrDefault();

    public IReadOnlyList<Balance> All(long accountId) =>
        Typed().Where(typed => typed.Balance.AccountId == accountId).Select(typed => typed.Balance).ToList();

    public IReadOnlyList<TypedBalance> Typed()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT id, account_id, date, cents, user_id, entered_at, from_statement FROM balance " +
            "WHERE id NOT IN (SELECT balance_id FROM balance_removed) ORDER BY date, id");
        using var reader = command.ExecuteReader();
        var balances = new List<TypedBalance>();
        while (reader.Read())
            balances.Add(new TypedBalance(
                reader.GetInt64(0),
                new Balance(reader.GetInt64(1), Date(reader, 2)!.Value, Euros(reader.GetInt64(3)), reader.GetString(4),
                    reader.GetInt64(6) != 0),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));

        return balances;
    }

    public bool EverTyped(long accountId) =>
        Scalar("SELECT EXISTS (SELECT 1 FROM balance WHERE account_id = $account)", ("$account", accountId)) is 1L;

    public decimal Buffer => Scalar("SELECT buffer_cents FROM pot_setting") is long cents ? Euros(cents) : DefaultBuffer;

    public decimal Stays => StaysSet().LastOrDefault()?.Amount ?? Moves.DefaultStays;

    public IReadOnlyList<StaysSet> StaysSet()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT date, cents FROM joint_stays ORDER BY id");
        using var reader = command.ExecuteReader();
        var set = new List<StaysSet>();
        while (reader.Read())
            set.Add(new StaysSet(Date(reader, 0)!.Value, Euros(reader.GetInt64(1))));

        return set;
    }

    public void SetStays(decimal stays, DateOnly date) => Scalar(
        "INSERT INTO joint_stays(date, cents) VALUES ($date, $cents)", ("$date", Text(date)), ("$cents", Cents(stays)));

    public long? SavedIn(string owner) =>
        Scalar("SELECT account_id FROM saved_in WHERE owner = $owner", ("$owner", owner)) as long?;

    public void SetSavedIn(string owner, long? accountId) => Scalar(
        accountId is null
            ? "DELETE FROM saved_in WHERE owner = $owner"
            : "INSERT INTO saved_in(owner, account_id) VALUES ($owner, $account) " +
              "ON CONFLICT(owner) DO UPDATE SET account_id = $account",
        ("$owner", owner), ("$account", accountId));

    public long Revision => Scalar("SELECT revision FROM pot_setting") as long? ?? 0;

    public long? BillsAccount
    {
        get
        {
            using var connection = database.Open();
            return ReadBillsAccount(connection, null);
        }
    }

    internal static long? ReadBillsAccount(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var chosen = Command(connection, transaction, "SELECT bills_account_id FROM pot_setting");
        using var only = Command(connection, transaction,
            "SELECT CASE WHEN count(*) = 1 THEN min(id) END FROM account WHERE kind = $kind",
            ("$kind", nameof(AccountKind.Bills)));
        return chosen.ExecuteScalar() as long? ?? only.ExecuteScalar() as long?;
    }

    public IReadOnlyDictionary<long, ReserveStart> ReserveStarts() =>
        ReserveHistory().ToDictionary(line => line.Key, line => line.Last());

    public ILookup<long, ReserveStart> ReserveHistory()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT line_id, date, cents FROM reserve_start ORDER BY date");
        using var reader = command.ExecuteReader();
        var starts = new List<(long Line, ReserveStart Start)>();
        while (reader.Read())
            starts.Add((reader.GetInt64(0), new ReserveStart(Date(reader, 1)!.Value, Euros(reader.GetInt64(2)))));

        return starts.ToLookup(start => start.Line, start => start.Start);
    }

    public IReadOnlyDictionary<long, int> DueMonths()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT line_id, month FROM due_month");
        using var reader = command.ExecuteReader();
        var months = new Dictionary<long, int>();
        while (reader.Read())
            months.Add(reader.GetInt64(0), reader.GetInt32(1));

        return months;
    }

    public PotChange Save(PotSettings settings, long seen)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        if (Revised(connection, transaction) != seen)
            throw new ChangedMeanwhileException();

        var starts = settings.ReserveStarts.ToDictionary(
            start => start.Key, start => (start.Value, StartOn(connection, transaction, start.Key, start.Value.Date)));
        var months = settings.DueMonths.ToDictionary(
            month => month.Key, month => (month.Value, Month(connection, transaction, month.Key)));
        Execute(connection, transaction,
            "INSERT INTO pot_setting(id, buffer_cents, revision) VALUES (1, COALESCE($buffer, $default), $revision) " +
            "ON CONFLICT(id) DO UPDATE SET buffer_cents = COALESCE($buffer, buffer_cents), revision = $revision",
            ("$buffer", settings.Buffer is { } buffer ? Cents(buffer) : null), ("$default", Cents(DefaultBuffer)),
            ("$revision", seen + 1));
        foreach (var (line, start) in settings.ReserveStarts)
            PutStart(connection, transaction, line, start);
        foreach (var (line, month) in settings.DueMonths)
            PutMonth(connection, transaction, line, month);

        transaction.Commit();
        Written?.Invoke();
        return new PotChange(starts, months);
    }

    public bool Stands(PotChange change)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        return Stands(connection, transaction, change);
    }

    public void Revert(PotChange change)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        if (!Stands(connection, transaction, change))
            throw new ChangedMeanwhileException();

        Execute(connection, transaction, "UPDATE pot_setting SET revision = revision + 1");
        foreach (var (line, (saved, before)) in change.ReserveStarts)
        {
            if (before is null)
                Execute(connection, transaction, "DELETE FROM reserve_start WHERE line_id = $line AND date = $date",
                    ("$line", line), ("$date", Text(saved.Date)));
            else
                PutStart(connection, transaction, line, before);
        }

        foreach (var (line, (_, before)) in change.DueMonths)
            PutMonth(connection, transaction, line, before);

        transaction.Commit();
        Written?.Invoke();
    }

    private static bool Stands(SqliteConnection connection, SqliteTransaction transaction, PotChange change) =>
        change.ReserveStarts.All(start =>
            StartOn(connection, transaction, start.Key, start.Value.Saved.Date) == start.Value.Saved)
        && change.DueMonths.All(month => Month(connection, transaction, month.Key) == month.Value.Saved);

    private static long Revised(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction, "SELECT COALESCE(MAX(revision), 0) FROM pot_setting");
        return (long)command.ExecuteScalar()!;
    }

    private static ReserveStart? StartOn(SqliteConnection connection, SqliteTransaction transaction, long line, DateOnly date)
    {
        using var command = Command(connection, transaction,
            "SELECT cents FROM reserve_start WHERE line_id = $line AND date = $date", ("$line", line), ("$date", Text(date)));
        return command.ExecuteScalar() is long cents ? new ReserveStart(date, Euros(cents)) : null;
    }

    private static int? Month(SqliteConnection connection, SqliteTransaction transaction, long line)
    {
        using var command = Command(connection, transaction,
            "SELECT month FROM due_month WHERE line_id = $line", ("$line", line));
        return command.ExecuteScalar() is long month ? (int)month : null;
    }

    private static void PutStart(SqliteConnection connection, SqliteTransaction transaction, long line, ReserveStart start) =>
        Execute(connection, transaction,
            "INSERT INTO reserve_start(line_id, date, cents) VALUES ($line, $date, $cents) " +
            "ON CONFLICT(line_id, date) DO UPDATE SET cents = $cents",
            ("$line", line), ("$date", Text(start.Date)), ("$cents", Cents(start.Amount)));

    private static void PutMonth(SqliteConnection connection, SqliteTransaction transaction, long line, int? month) =>
        Execute(connection, transaction,
            month is null
                ? "DELETE FROM due_month WHERE line_id = $line"
                : "INSERT INTO due_month(line_id, month) VALUES ($line, $month) " +
                  "ON CONFLICT(line_id) DO UPDATE SET month = $month",
            ("$line", line), ("$month", month));

    private object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = Command(connection, null, sql, parameters);
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }
}
