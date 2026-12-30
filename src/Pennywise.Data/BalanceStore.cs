using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record PotSettings(
    decimal Buffer,
    long? BillsAccount,
    IReadOnlyDictionary<long, ReserveStart> ReserveStarts,
    IReadOnlyDictionary<long, int?> DueMonths);

public sealed class BalanceStore(Database database)
{
    private const decimal DefaultBuffer = 250m;

    public event Action? Written;

    public void Add(Balance balance)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "INSERT INTO balance(account_id, date, cents, user_id, entered_at) " +
            "VALUES ($account, $date, $cents, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
            ("$account", balance.AccountId), ("$date", Text(balance.Date)), ("$cents", Cents(balance.Amount)),
            ("$user", balance.UserId));
        command.ExecuteNonQuery();
    }

    public Balance? Last(long accountId) => All(accountId).LastOrDefault();

    public IReadOnlyList<Balance> All(long accountId)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT date, cents, user_id FROM balance WHERE account_id = $account ORDER BY date, id", ("$account", accountId));
        using var reader = command.ExecuteReader();
        var balances = new List<Balance>();
        while (reader.Read())
            balances.Add(new Balance(accountId, Date(reader, 0)!.Value, Euros(reader.GetInt64(1)), reader.GetString(2)));

        return balances;
    }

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
            "INSERT INTO pot_setting(id, buffer_cents, bills_account_id, revision) VALUES (1, $buffer, $account, $revision) " +
            "ON CONFLICT(id) DO UPDATE SET buffer_cents = $buffer, bills_account_id = $account, revision = $revision",
            ("$buffer", Cents(settings.Buffer)), ("$account", settings.BillsAccount), ("$revision", seen + 1));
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
