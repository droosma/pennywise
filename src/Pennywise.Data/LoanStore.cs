using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record LoanSnapshot(long LoanId, Loan? Loan, IReadOnlyList<LoanLink> Links);

public sealed class LoanStore(Database database)
{
    private const string Now = "strftime('%Y-%m-%dT%H:%M:%SZ', 'now')";

    public event Action? Written;

    public LoanBook Book()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return new LoanBook(Loans(connection, transaction), Links(connection, transaction),
            Declined(connection, transaction));
    }

    public LoanSnapshot Snapshot(long loanId)
    {
        var book = Book();
        return new LoanSnapshot(loanId, book.Loans.SingleOrDefault(loan => loan.Id == loanId),
            book.Links.Where(link => link.LoanId == loanId).ToList());
    }

    public void Restore(LoanSnapshot snapshot, string userId) => Write((connection, transaction) =>
    {
        Delete(connection, transaction, snapshot.LoanId);
        if (snapshot.Loan is not { } loan)
            return true;

        Execute(connection, transaction,
            "INSERT INTO loan(id, account_id, from_account_id, name, user_id, lent_at, asked_on, stays_cost_on) " +
            $"VALUES ($id, $account, $from, $name, $user, {Now}, $asked, $cost)",
            ("$id", loan.Id), ("$account", loan.AccountId), ("$from", loan.ComesBackFrom), ("$name", loan.Name),
            ("$user", userId), ("$asked", Text(loan.AskedOn)), ("$cost", Text(loan.StaysCostOn)));
        foreach (var link in snapshot.Links)
            Link(connection, transaction, link.LoanId, link.TransactionId, link.Role, link.Amount, userId);

        return true;
    });

    public long Borrow(long costId, long accountId, long? comesBackFrom, string userId) => Write((connection, transaction) =>
    {
        using var known = Command(connection, transaction,
            "SELECT loan_id FROM loan_link WHERE transaction_id = $id AND role = $role",
            ("$id", costId), ("$role", LoanRole.Cost));
        if (known.ExecuteScalar() is long loan)
        {
            Execute(connection, transaction, "UPDATE loan SET from_account_id = $from WHERE id = $id",
                ("$from", comesBackFrom), ("$id", loan));
            return loan;
        }

        var id = Add(connection, transaction, accountId, comesBackFrom, null, userId);
        Cost(connection, transaction, id, costId, userId);
        return id;
    });

    public long BorrowWithTransfer(long transferId, long accountId, long? comesBackFrom, string? name,
        IReadOnlyList<long> costs, string userId) => Write((connection, transaction) =>
    {
        using var used = Command(connection, transaction,
            "SELECT count(*) FROM loan_link WHERE transaction_id = $id AND role = $role",
            ("$id", transferId), ("$role", LoanRole.Borrowed));
        if ((long)used.ExecuteScalar()! > 0)
            throw new InvalidOperationException("Nothing is saved: this transfer is borrowed money already.");

        var id = Add(connection, transaction, accountId, comesBackFrom, name, userId);
        Link(connection, transaction, id, transferId, LoanRole.Borrowed, Amount(connection, transaction, transferId), userId);
        foreach (var cost in costs)
            Cost(connection, transaction, id, cost, userId);

        return id;
    });

    public void Unborrow(long loanId) => Write((connection, transaction) =>
    {
        Delete(connection, transaction, loanId);
        return true;
    });

    public void PutBack(long transferId, IReadOnlyList<(long LoanId, decimal Amount)> shares, string userId) =>
        Write((connection, transaction) =>
        {
            if (shares.Count == 0)
                throw new InvalidOperationException("Nothing is saved: nothing is open that this money can pay back.");

            foreach (var (loanId, amount) in shares)
            {
                using var open = Command(connection, transaction,
                    "SELECT coalesce((SELECT cents FROM loan_link WHERE loan_id = l.id AND role = $borrowed), " +
                    "(SELECT sum(cents) FROM loan_link WHERE loan_id = l.id AND role = $cost), 0) - " +
                    "(SELECT coalesce(sum(cents), 0) FROM loan_link WHERE loan_id = l.id AND role = $back), " +
                    "(SELECT abs(cents) FROM bank_transaction WHERE id = $transfer) - " +
                    "(SELECT coalesce(sum(cents), 0) FROM loan_link WHERE transaction_id = $transfer AND role = $back) " +
                    "FROM loan l WHERE l.id = $loan",
                    ("$loan", loanId), ("$transfer", transferId), ("$borrowed", LoanRole.Borrowed),
                    ("$cost", LoanRole.Cost), ("$back", LoanRole.PutBack));
                using (var reader = open.ExecuteReader())
                {
                    if (!reader.Read() || reader.IsDBNull(1))
                        throw new InvalidOperationException("Nothing is saved: this money is not borrowed any more.");
                    var cents = Cents(amount);
                    if (cents > reader.GetInt64(0) || cents > reader.GetInt64(1))
                        throw new InvalidOperationException("Nothing is saved: more would come back than is still open.");
                }

                Link(connection, transaction, loanId, transferId, LoanRole.PutBack, amount, userId);
            }

            return true;
        });

    public void Unlink(long transferId) => Update(
        "DELETE FROM loan_link WHERE transaction_id = $id AND role = $role",
        ("$id", transferId), ("$role", LoanRole.PutBack));

    public void ComesBackFrom(long loanId, long? accountId) =>
        Update("UPDATE loan SET from_account_id = $from WHERE id = $id", ("$from", accountId), ("$id", loanId));

    public void StillComing(long loanId, DateOnly? askedOn) =>
        Update("UPDATE loan SET asked_on = $on WHERE id = $id", ("$on", Text(askedOn)), ("$id", loanId));

    public void StaysCost(long loanId, DateOnly? since) =>
        Update("UPDATE loan SET stays_cost_on = $on WHERE id = $id", ("$on", Text(since)), ("$id", loanId));

    public void Decline(string key, string userId) => Update(
        $"INSERT OR IGNORE INTO loan_declined(key, user_id, declined_at) VALUES ($key, $user, {Now})",
        ("$key", key), ("$user", userId));

    public void Allow(string key) => Update("DELETE FROM loan_declined WHERE key = $key", ("$key", key));

    private void Update(string sql, params (string Name, object? Value)[] parameters) =>
        Write((connection, transaction) =>
        {
            Execute(connection, transaction, sql, parameters);
            return true;
        });

    private T Write<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        T result;
        using (var connection = database.Open())
        {
            using var transaction = connection.BeginTransaction();
            result = work(connection, transaction);
            transaction.Commit();
        }

        Written?.Invoke();
        return result;
    }

    private static long Add(SqliteConnection connection, SqliteTransaction transaction, long accountId,
        long? comesBackFrom, string? name, string userId) =>
        Insert(connection, transaction,
            $"INSERT INTO loan(account_id, from_account_id, name, user_id, lent_at) VALUES ($account, $from, $name, $user, {Now})",
            ("$account", accountId), ("$from", comesBackFrom), ("$name", name), ("$user", userId));

    private static void Cost(SqliteConnection connection, SqliteTransaction transaction, long loanId, long costId,
        string userId) =>
        Link(connection, transaction, loanId, costId, LoanRole.Cost, Amount(connection, transaction, costId), userId);

    private static decimal Amount(SqliteConnection connection, SqliteTransaction transaction, long transactionId)
    {
        using var command = Command(connection, transaction, "SELECT abs(cents) FROM bank_transaction WHERE id = $id",
            ("$id", transactionId));
        return command.ExecuteScalar() is long cents
            ? Euros(cents)
            : throw new ArgumentException($"There is no transaction {transactionId}.", nameof(transactionId));
    }

    private static void Link(SqliteConnection connection, SqliteTransaction transaction, long loanId,
        long transactionId, string role, decimal amount, string userId) =>
        Execute(connection, transaction,
            $"INSERT INTO loan_link(loan_id, transaction_id, role, cents, user_id, linked_at) VALUES ($loan, $transaction, $role, $cents, $user, {Now})",
            ("$loan", loanId), ("$transaction", transactionId), ("$role", role), ("$cents", Cents(amount)), ("$user", userId));

    private static void Delete(SqliteConnection connection, SqliteTransaction transaction, long loanId) =>
        Execute(connection, transaction, "DELETE FROM loan WHERE id = $id", ("$id", loanId));

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }

    private static List<Loan> Loans(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT id, account_id, from_account_id, name, asked_on, stays_cost_on FROM loan ORDER BY id");
        using var reader = command.ExecuteReader();
        var loans = new List<Loan>();
        while (reader.Read())
            loans.Add(new Loan(reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), Date(reader, 4), Date(reader, 5)));

        return loans;
    }

    private static List<LoanLink> Links(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT loan_id, transaction_id, role, cents FROM loan_link ORDER BY loan_id, role, transaction_id");
        using var reader = command.ExecuteReader();
        var links = new List<LoanLink>();
        while (reader.Read())
            links.Add(new LoanLink(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), Euros(reader.GetInt64(3))));

        return links;
    }

    private static HashSet<string> Declined(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction, "SELECT key FROM loan_declined");
        using var reader = command.ExecuteReader();
        var keys = new HashSet<string>();
        while (reader.Read())
            keys.Add(reader.GetString(0));

        return keys;
    }
}
