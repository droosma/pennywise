using System.Globalization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record PotSettings(
    decimal Buffer,
    IReadOnlyDictionary<long, ReserveStart> ReserveStarts,
    IReadOnlyDictionary<long, int?> DueMonths);

public sealed record TypedBalance(long Id, Balance Balance, DateTimeOffset EnteredAt);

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
            "SELECT id, account_id, date, cents, user_id, entered_at FROM balance " +
            "WHERE id NOT IN (SELECT balance_id FROM balance_removed) ORDER BY date, id");
        using var reader = command.ExecuteReader();
        var balances = new List<TypedBalance>();
        while (reader.Read())
            balances.Add(new TypedBalance(
                reader.GetInt64(0),
                new Balance(reader.GetInt64(1), Date(reader, 2)!.Value, Euros(reader.GetInt64(3)), reader.GetString(4)),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));

        return balances;
    }

    public bool EverTyped(long accountId) =>
        Scalar("SELECT EXISTS (SELECT 1 FROM balance WHERE account_id = $account)", ("$account", accountId)) is 1L;

    public decimal Buffer => Scalar("SELECT buffer_cents FROM pot_setting") is long cents ? Euros(cents) : DefaultBuffer;

    public long Revision => Scalar("SELECT revision FROM pot_setting") as long? ?? 0;

    public long? BillsAccount =>
        Scalar("SELECT bills_account_id FROM pot_setting") as long?
        ?? Scalar("SELECT CASE WHEN count(*) = 1 THEN min(id) END FROM account WHERE kind = $kind",
            ("$kind", nameof(AccountKind.Bills))) as long?;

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

    public void Save(PotSettings settings, long seen)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using (var revision = Command(connection, transaction, "SELECT COALESCE(MAX(revision), 0) FROM pot_setting"))
        {
            if ((long)revision.ExecuteScalar()! != seen)
                throw new ChangedMeanwhileException();
        }

        Execute(connection, transaction,
            "INSERT INTO pot_setting(id, buffer_cents, revision) VALUES (1, $buffer, $revision) " +
            "ON CONFLICT(id) DO UPDATE SET buffer_cents = $buffer, revision = $revision",
            ("$buffer", Cents(settings.Buffer)), ("$revision", seen + 1));
        foreach (var (line, start) in settings.ReserveStarts)
            Execute(connection, transaction,
                "INSERT INTO reserve_start(line_id, date, cents) VALUES ($line, $date, $cents) " +
                "ON CONFLICT(line_id, date) DO UPDATE SET cents = $cents",
                ("$line", line), ("$date", Text(start.Date)), ("$cents", Cents(start.Amount)));
        foreach (var (line, month) in settings.DueMonths)
            Execute(connection, transaction,
                month is null
                    ? "DELETE FROM due_month WHERE line_id = $line"
                    : "INSERT INTO due_month(line_id, month) VALUES ($line, $month) " +
                      "ON CONFLICT(line_id) DO UPDATE SET month = $month",
                ("$line", line), ("$month", month));

        transaction.Commit();
        Written?.Invoke();
    }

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
