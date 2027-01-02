using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed class SettlementStore(Database database)
{
    private const string PaidForKind = "PaidFor";
    private const string PlacedAlready = "Nothing is settled: one of these payments is placed already. Load the page again.";

    public event Action? Released;

    public IReadOnlyList<long> Settle(IReadOnlyList<Together> groups, string userId,
        IReadOnlyList<(long TransactionId, Placement.Deposit Deposit)>? deposits = null)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var (transactionId, deposit) in deposits ?? [])
        {
            if (Seen(connection, transaction, transactionId).AsTransfer is not null)
                throw new InvalidOperationException(
                    "A deposit was placed in the meantime, so nothing is saved. Check the list and try again.");

            TransactionStore.Place(connection, transaction, transactionId, deposit, new PlacedBy.Person(userId));
        }

        var made = new List<long>();
        foreach (var group in groups)
        {
            var advance = group.With is PaidWith.PaidBack or PaidWith.PassedOn
                ? Advances(connection, transaction).SingleOrDefault(open => open.PaymentId == group.Payment.Id)
                : null;
            var id = advance is null
                ? Settle(connection, transaction, group, userId)
                : Repay(connection, transaction, advance, group.Others, userId);
            if (id is { } settlement)
                made.Add(settlement);
        }

        TransactionStore.PairAndCommit(connection, transaction);
        return made;
    }

    public void Undo(long groupId)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        TakeApart(connection, transaction, groupId);
        TransactionStore.PairAndCommit(connection, transaction);
        Released?.Invoke();
    }

    public void PaidFor(long paymentId, string person, string userId) => PaidFor([paymentId], person, userId);

    public void PaidFor(IReadOnlyList<long> paymentIds, string person, string userId)
    {
        if (string.IsNullOrWhiteSpace(person))
            throw new ArgumentException("Say who the payment was for.", nameof(person));

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var paymentId in paymentIds)
        {
            var (amount, placed, _) = Seen(connection, transaction, paymentId);
            if (amount >= 0)
                throw new InvalidOperationException("Only money that went out can be paid for somebody.");
            if (placed is not null)
                throw new InvalidOperationException("This payment is placed already. Load the page again.");

            var id = Add(connection, transaction, PaidForKind, paymentId, 0, person.Trim(), null, userId);
            TransactionStore.Place(connection, transaction, paymentId, new Placement.Settled(id),
                new PlacedBy.Person(userId));
        }

        TransactionStore.PairAndCommit(connection, transaction);
    }

    public IReadOnlySet<long> Members()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT transaction_id FROM settlement_member");
        using var reader = command.ExecuteReader();
        var members = new HashSet<long>();
        while (reader.Read())
            members.Add(reader.GetInt64(0));

        return members;
    }

    public IReadOnlyList<SettledGroup> Answered()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT s.id, s.kind, m.transaction_id FROM settlement s JOIN (" +
            "SELECT settlement_id, transaction_id FROM allocation WHERE settlement_id IS NOT NULL " +
            "UNION SELECT settlement_id, transaction_id FROM settlement_member) m ON m.settlement_id = s.id " +
            "WHERE s.kind <> $paidFor AND s.advance_id IS NULL ORDER BY s.id, m.transaction_id",
            ("$paidFor", PaidForKind));
        using var reader = command.ExecuteReader();
        var rows = new List<(long Id, PaidWith With, long Member)>();
        while (reader.Read())
            rows.Add((reader.GetInt64(0), Enum.Parse<PaidWith>(reader.GetString(1)), reader.GetInt64(2)));

        return rows.GroupBy(row => (row.Id, row.With))
            .Select(group => new SettledGroup(group.Key.With, group.Select(row => row.Member).ToList()))
            .ToList();
    }

    public IReadOnlyList<long> Behind(long advanceId)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT a.transaction_id FROM allocation a JOIN settlement s ON s.id = a.settlement_id " +
            "WHERE s.id = $id OR s.advance_id = $id ORDER BY a.transaction_id", ("$id", advanceId));
        using var reader = command.ExecuteReader();
        var payments = new List<long>();
        while (reader.Read())
            payments.Add(reader.GetInt64(0));

        return payments;
    }

    public IReadOnlySet<string> Declined()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT key FROM together_declined");
        using var reader = command.ExecuteReader();
        var keys = new HashSet<string>();
        while (reader.Read())
            keys.Add(reader.GetString(0));

        return keys;
    }

    public void Decline(IReadOnlyList<string> keys, string userId)
    {
        Each(keys,
            "INSERT OR IGNORE INTO together_declined(key, user_id, declined_at) " +
            "VALUES ($key, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))", ("$user", userId));
        if (keys.Count > 0)
            Released?.Invoke();
    }

    public void Allow(IReadOnlyList<string> keys) => Each(keys, "DELETE FROM together_declined WHERE key = $key");

    private void Each(IReadOnlyList<string> keys, string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var key in keys)
        {
            using var command = Command(connection, transaction, sql, [("$key", key), .. parameters]);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<Advance> Open() =>
        All().Where(advance => !Settlements.Closes(advance.Amount, advance.Back)).ToList();

    public IReadOnlyList<Advance> All()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return Advances(connection, transaction);
    }

    private static void TakeApart(SqliteConnection connection, SqliteTransaction transaction, long groupId)
    {
        using var unplace = Command(connection, transaction,
            "DELETE FROM allocation WHERE settlement_id IN " +
            "(SELECT id FROM settlement WHERE id = $id OR advance_id = $id)", ("$id", groupId));
        unplace.ExecuteNonQuery();
        using var delete = Command(connection, transaction, "DELETE FROM settlement WHERE id = $id", ("$id", groupId));
        delete.ExecuteNonQuery();
    }

    internal static void TakeApartAll(SqliteConnection connection, SqliteTransaction transaction, string payments,
        params (string Name, object? Value)[] parameters)
    {
        var groups = new List<long>();
        using (var command = Command(connection, transaction,
            $"SELECT settlement_id FROM allocation WHERE settlement_id IS NOT NULL AND transaction_id IN ({payments}) " +
            $"UNION SELECT settlement_id FROM settlement_member WHERE transaction_id IN ({payments})", parameters))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
                groups.Add(reader.GetInt64(0));
        }

        foreach (var group in groups)
            TakeApart(connection, transaction, group);
    }

    private static long? Settle(SqliteConnection connection, SqliteTransaction transaction, Together group, string userId)
    {
        var account = group.With is PaidWith.FromPot or PaidWith.FromBills
            ? TransactionStore.ReadAccounts(connection, transaction).SingleOrDefault(own => own.Id == group.AccountId)
                ?? throw new ArgumentException("Money from an own account needs that account.", nameof(group))
            : null;
        var placing = new List<(long Id, bool Transfer)>();
        var recognised = new List<long>();
        foreach (var member in group.Others.Prepend(group.Payment))
        {
            var transfer = account is not null
                && Account.Normalize(member.Transaction.CounterAccount) == Account.Normalize(account.Number);
            if (group.With == PaidWith.FromBills && !transfer)
                continue;

            var (_, placed, settled) = Seen(connection, transaction, member.Id);
            if (placed == true && (account is null || transfer))
            {
                if (settled is null)
                    recognised.Add(member.Id);
                else if (group.With != PaidWith.FromBills || settled != (nameof(PaidWith.FromBills), group.Payment.Id))
                    throw new InvalidOperationException(PlacedAlready);

                continue;
            }

            if (placed is not null)
                throw new InvalidOperationException(PlacedAlready);

            placing.Add((member.Id, transfer));
        }

        if (placing.Count == 0)
            return null;

        var id = Add(connection, transaction, group.With.ToString(), group.Payment.Id, group.Difference, group.Person,
            null, userId);
        foreach (var memberId in recognised)
            Insert(connection, transaction,
                "INSERT INTO settlement_member(transaction_id, settlement_id) VALUES ($id, $settlement)",
                ("$id", memberId), ("$settlement", id));
        foreach (var (memberId, transfer) in placing)
        {
            Placement placement = account is null ? new Placement.Settled(id)
                : transfer ? new Placement.Transfer(account.Id)
                : new Placement.Outside($"Paid from {account.Name}");
            TransactionStore.Place(connection, transaction, memberId, placement, new PlacedBy.Person(userId), id);
        }

        return id;
    }

    private static long Repay(SqliteConnection connection, SqliteTransaction transaction, Advance advance,
        IReadOnlyList<StoredTransaction> repayments, string userId)
    {
        if (Settlements.Closes(advance.Amount, advance.Back))
            throw new InvalidOperationException("Nothing is settled: this advance has come back already.");

        var open = advance.Amount - advance.Back;
        var came = 0m;
        foreach (var repayment in repayments)
        {
            var (amount, placed, _) = Seen(connection, transaction, repayment.Id);
            if (amount <= 0)
                throw new InvalidOperationException("Nothing is settled: only money that came in pays an advance back.");
            if (placed is not null)
                throw new InvalidOperationException(PlacedAlready);

            came += amount;
        }

        if (came > open && !Settlements.Near(open, came))
            throw new InvalidOperationException("Nothing is settled: more came back than is still open.");

        var id = Add(connection, transaction, nameof(PaidWith.PaidBack), advance.PaymentId, 0, advance.For,
            advance.Id, userId);
        foreach (var repayment in repayments)
            TransactionStore.Place(connection, transaction, repayment.Id, new Placement.Settled(id),
                new PlacedBy.Person(userId));

        return id;
    }

    private static long Add(SqliteConnection connection, SqliteTransaction transaction, string kind, long paymentId,
        decimal difference, string? person, long? advanceId, string userId) =>
        Insert(connection, transaction,
            "INSERT INTO settlement(kind, payment_id, difference_cents, person, advance_id, user_id, settled_at) " +
            "VALUES ($kind, $payment, $difference, $person, $advance, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
            ("$kind", kind), ("$payment", paymentId), ("$difference", Cents(difference)), ("$person", person),
            ("$advance", advanceId), ("$user", userId));

    private static (decimal Amount, bool? AsTransfer, (string Kind, long PaymentId)? SettledIn) Seen(
        SqliteConnection connection, SqliteTransaction transaction, long transactionId)
    {
        using var command = Command(connection, transaction,
            "SELECT t.cents, a.transaction_id, a.other_account_id, s.kind, s.payment_id FROM bank_transaction t " +
            "LEFT JOIN allocation a ON a.transaction_id = t.id " +
            "LEFT JOIN settlement_member m ON m.transaction_id = t.id " +
            "LEFT JOIN settlement s ON s.id = coalesce(a.settlement_id, m.settlement_id) " +
            "WHERE t.id = $id LIMIT 1", ("$id", transactionId));
        using var inEvent = Command(connection, transaction,
            "SELECT count(*) FROM event_member WHERE transaction_id = $id", ("$id", transactionId));
        if ((long)inEvent.ExecuteScalar()! > 0)
            throw new InvalidOperationException("Nothing is settled: one of these payments is part of an event.");

        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (Euros(reader.GetInt64(0)), reader.IsDBNull(1) ? null : !reader.IsDBNull(2),
                reader.IsDBNull(3) ? null : (reader.GetString(3), reader.GetInt64(4)))
            : throw new ArgumentException($"There is no transaction {transactionId}.", nameof(transactionId));
    }

    private static List<Advance> Advances(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT s.id, s.payment_id, s.person, -t.cents, t.date, " +
            "(SELECT coalesce(sum(a.cents), 0) FROM settlement r JOIN allocation a ON a.settlement_id = r.id " +
            "WHERE r.advance_id = s.id) " +
            "FROM settlement s JOIN bank_transaction t ON t.id = s.payment_id " +
            "WHERE s.kind = $kind ORDER BY t.date, s.id", ("$kind", PaidForKind));
        using var reader = command.ExecuteReader();
        var advances = new List<Advance>();
        while (reader.Read())
            advances.Add(new Advance(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                Euros(reader.GetInt64(3)), Euros(reader.GetInt64(5)), Date(reader, 4)!.Value));

        return advances;
    }
}
