using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record EventChange(long Id, HouseholdEvent? Before, HouseholdEvent? After);

public sealed partial class TransactionStore
{
    public IReadOnlyList<HouseholdEvent> Events()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return ReadEvents(connection, transaction);
    }

    public IReadOnlyList<Payment> StoredPayments()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return AsStored(connection, transaction);
    }

    public EventChange SaveEvent(long? id, string name, long lineId, bool keepLeftOver, IReadOnlyList<long> members,
        string userId) => WriteBesideParts((connection, transaction) =>
    {
        var called = name.Trim();
        if (called.Length == 0)
            throw new InvalidOperationException("Give the event a name. Nothing is saved.");
        if (called.Length > Core.Events.NameLength)
            throw new InvalidOperationException(
                $"The name is longer than {Core.Events.NameLength} characters. Nothing is saved.");

        var events = ReadEvents(connection, transaction);
        var before = id is { } known
            ? events.SingleOrDefault(one => one.Id == known)
                ?? throw new InvalidOperationException("This event was taken apart in the meantime. Nothing is saved.")
            : null;
        var chosen = members.Distinct().Order().ToList();
        var payments = Core.Events.Counted(AsStored(connection, transaction), events).ToDictionary(payment => payment.Id);
        if (chosen.Any(member => !payments.ContainsKey(member)))
            throw new InvalidOperationException("One of these payments does not exist any more. Nothing is saved.");

        var accounts = ReadAccounts(connection, transaction);
        var settled = SettledMembers(connection, transaction);
        foreach (var member in chosen)
        {
            if (Core.Events.Refusal(payments[member], accounts, settled, id) is { } refusal)
                throw new InvalidOperationException(
                    $"{payments[member].Transaction.CounterName} {refusal}. Nothing is saved.".TrimStart());
        }

        if (chosen.All(member => payments[member].Transaction.Amount >= 0))
            throw new InvalidOperationException(
                "An event needs at least one cost. Nothing is saved.");

        using var line = Command(connection, transaction, "SELECT count(*) FROM budget_line WHERE id = $id", ("$id", lineId));
        if ((long)line.ExecuteScalar()! == 0)
            throw new InvalidOperationException("Choose a budget line for the rest. Nothing is saved.");

        var made = id ?? Insert(connection, transaction,
            "INSERT INTO household_event(name, line_id, keep_left_over, user_id, changed_at) " +
            "VALUES ($name, $line, $keep, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
            ("$name", called), ("$line", lineId), ("$keep", keepLeftOver ? 1 : 0), ("$user", userId));
        var after = new HouseholdEvent(made, called, lineId, keepLeftOver, chosen);
        KeepEvent(connection, transaction, after, userId);
        return new EventChange(made, before, after);
    });

    public EventChange? TakeApart(long id) => WriteBesideParts((connection, transaction) =>
    {
        var before = ReadEvents(connection, transaction).SingleOrDefault(one => one.Id == id);
        if (before is null)
            return null;

        Execute(connection, transaction, "DELETE FROM household_event WHERE id = $id", ("$id", id));
        return new EventChange(id, before, null);
    });

    public bool UndoEvent(EventChange change, string userId) => WriteBesideParts((connection, transaction) =>
    {
        var events = ReadEvents(connection, transaction);
        var now = events.SingleOrDefault(one => one.Id == change.Id);
        if (!Alike(now, change.After))
            return false;

        if (change.Before is not { } before)
        {
            Execute(connection, transaction, "DELETE FROM household_event WHERE id = $id", ("$id", change.Id));
            return true;
        }

        var settled = SettledMembers(connection, transaction);
        var accounts = ReadAccounts(connection, transaction);
        var payments = Core.Events.Counted(AsStored(connection, transaction), events).ToDictionary(payment => payment.Id);
        if (before.Members.Any(member => !payments.TryGetValue(member, out var payment)
            || Core.Events.Refusal(payment, accounts, settled, before.Id) is not null))
        {
            return false;
        }

        if (now is null)
            Execute(connection, transaction,
                "INSERT INTO household_event(id, name, line_id, keep_left_over, user_id, changed_at) " +
                "VALUES ($id, $name, $line, $keep, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
                ("$id", before.Id), ("$name", before.Name), ("$line", before.LineId),
                ("$keep", before.KeepLeftOver ? 1 : 0), ("$user", userId));
        KeepEvent(connection, transaction, before, userId);
        return true;
    });

    private static bool Alike(HouseholdEvent? one, HouseholdEvent? other) =>
        one is null || other is null
            ? one is null && other is null
            : one.Name == other.Name && one.LineId == other.LineId && one.KeepLeftOver == other.KeepLeftOver
                && one.Members.SequenceEqual(other.Members);

    private static void KeepEvent(SqliteConnection connection, SqliteTransaction transaction, HouseholdEvent kept,
        string userId)
    {
        Execute(connection, transaction,
            "UPDATE household_event SET name = $name, line_id = $line, keep_left_over = $keep, user_id = $user, " +
            "changed_at = strftime('%Y-%m-%dT%H:%M:%SZ', 'now') WHERE id = $id",
            ("$id", kept.Id), ("$name", kept.Name), ("$line", kept.LineId), ("$keep", kept.KeepLeftOver ? 1 : 0),
            ("$user", userId));
        Execute(connection, transaction, "DELETE FROM event_member WHERE event_id = $id", ("$id", kept.Id));
        foreach (var member in kept.Members)
            Execute(connection, transaction,
                "INSERT INTO event_member(transaction_id, event_id) VALUES ($payment, $id)",
                ("$payment", member), ("$id", kept.Id));
    }

    private static HashSet<long> SettledMembers(SqliteConnection connection, SqliteTransaction transaction) =>
        Ids(connection, transaction,
            "SELECT transaction_id FROM settlement_member UNION " +
            "SELECT transaction_id FROM allocation WHERE settlement_id IS NOT NULL UNION " +
            "SELECT payment_id FROM settlement");

    private static List<Payment> AsStored(SqliteConnection connection, SqliteTransaction transaction)
    {
        var parts = Parts(connection, transaction, null);
        return Transactions(connection, transaction, "")
            .Select(stored => new Payment(stored.Id, stored.AccountId, stored.Transaction, parts[stored.Id].ToList()))
            .ToList();
    }

    private static List<HouseholdEvent> ReadEvents(SqliteConnection connection, SqliteTransaction transaction)
    {
        var members = new List<(long Event, long Payment)>();
        using (var command = Command(connection, transaction,
            "SELECT event_id, transaction_id FROM event_member ORDER BY event_id, transaction_id"))
        {
            using var rows = command.ExecuteReader();
            while (rows.Read())
                members.Add((rows.GetInt64(0), rows.GetInt64(1)));
        }

        var byEvent = members.ToLookup(member => member.Event, member => member.Payment);
        using var events = Command(connection, transaction,
            "SELECT id, name, line_id, keep_left_over FROM household_event ORDER BY id");
        using var reader = events.ExecuteReader();
        var found = new List<HouseholdEvent>();
        while (reader.Read())
            found.Add(new HouseholdEvent(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2),
                reader.GetInt64(3) != 0, byEvent[reader.GetInt64(0)].ToList()));

        return found;
    }
}
