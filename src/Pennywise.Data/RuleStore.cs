using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed class RuleStore(Database database)
{
    public IReadOnlyList<Rule> All()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        return All(connection, transaction);
    }

    internal static List<Rule> All(SqliteConnection connection, SqliteTransaction transaction)
    {
        var lines = Lines(connection, transaction);
        using var command = Command(connection, transaction,
            "SELECT id, counter_account, creditor_id, mandate, text_contains, money_in, other_account_id, outside_reason, " +
            "deposit_person, lowest_cents, highest_cents, bill_party, shop, exact FROM rule ORDER BY id");
        using var reader = command.ExecuteReader();
        var rules = new List<Rule>();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            RuleTarget target = !reader.IsDBNull(6) ? new RuleTarget.Transfer(reader.GetInt64(6))
                : !reader.IsDBNull(7) ? new RuleTarget.Outside(reader.GetString(7))
                : !reader.IsDBNull(8) ? new RuleTarget.Deposit(reader.GetString(8))
                : !reader.IsDBNull(11) ? new RuleTarget.Bill(reader.GetString(11))
                : new RuleTarget.Lines(lines[id].ToList());
            rules.Add(new Rule(id, Optional(reader, 1), Optional(reader, 2), Optional(reader, 3), Optional(reader, 4),
                reader.IsDBNull(5) ? null : reader.GetBoolean(5), target,
                reader.IsDBNull(9) ? null : new AmountRange(Euros(reader.GetInt64(9)), Euros(reader.GetInt64(10))), Optional(reader, 12), reader.GetBoolean(13)));
        }

        return rules;
    }

    public IReadOnlyList<BillParts> Bills()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return Bills(connection, transaction);
    }

    public BillParts? SaidOnce(long transactionId)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = Command(connection, transaction,
            "SELECT id, from_date FROM bill_parts WHERE transaction_id = $id ORDER BY id DESC LIMIT 1", ("$id", transactionId));
        using var reader = command.ExecuteReader();
        if (!reader.Read() || !reader.IsDBNull(1))
            return null;

        var said = reader.GetInt64(0);
        return Bills(connection, transaction).Single(bill => bill.Id == said);
    }

    internal static List<BillParts> Bills(SqliteConnection connection, SqliteTransaction transaction)
    {
        var parts = new List<(long Bill, BillPart Part)>();
        using (var command = Command(connection, transaction, "SELECT bill_id, line_id, cents FROM bill_part ORDER BY bill_id, line_id"))
        {
            using var rows = command.ExecuteReader();
            while (rows.Read())
                parts.Add((rows.GetInt64(0), new BillPart(rows.GetInt64(1), Euros(rows.GetInt64(2)))));
        }

        var of = parts.ToLookup(part => part.Bill, part => part.Part);
        using var bills = Command(connection, transaction, "SELECT id, party_key, from_date FROM bill_parts ORDER BY id");
        using var reader = bills.ExecuteReader();
        var known = new List<BillParts>();
        while (reader.Read())
            known.Add(new BillParts(reader.GetInt64(0), reader.GetString(1), of[reader.GetInt64(0)].ToList(), Date(reader, 2)));

        return known;
    }

    public long Add(Rule rule, string userId)
    {
        if (rule.Target is RuleTarget.Lines { Ids.Count: 0 })
            throw new ArgumentException("A rule names at least one line.", nameof(rule));

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var id = Add(connection, transaction, rule, userId);
        transaction.Commit();
        return id;
    }

    internal static long Add(SqliteConnection connection, SqliteTransaction transaction, Rule rule, string userId,
        long? keptId = null, string? createdAt = null)
    {
        if (rule.Target is RuleTarget.Deposit != rule.Amounts is not null)
            throw new ArgumentException("A rule for a deposit, and only that, has an amount range.", nameof(rule));
        if (rule.Target is RuleTarget.Deposit deposit)
            TransactionStore.RequirePerson(deposit.Person, nameof(rule));
        if (rule.Amounts is { } amounts && amounts.Lowest > amounts.Highest)
            throw new ArgumentException("The lowest amount of a rule is not above the highest.", nameof(rule));

        var id = Insert(connection, transaction,
            "INSERT INTO rule(id, counter_account, creditor_id, mandate, text_contains, money_in, other_account_id, " +
            "outside_reason, user_id, created_at, deposit_person, lowest_cents, highest_cents, bill_party, shop, exact) " +
            "VALUES ($id, $counter, $creditor, $mandate, $text, $moneyIn, $other, $reason, $user, " +
            "coalesce($at, strftime('%Y-%m-%dT%H:%M:%SZ', 'now')), $person, $lowest, $highest, $party, $shop, $exact)",
            ("$id", keptId), ("$at", createdAt), ("$counter", rule.CounterAccount), ("$creditor", rule.CreditorId), ("$mandate", rule.Mandate),
            ("$text", rule.TextContains), ("$shop", rule.Shop), ("$exact", rule.Exact), ("$moneyIn", rule.MoneyIn),
            ("$other", (rule.Target as RuleTarget.Transfer)?.AccountId),
            ("$reason", (rule.Target as RuleTarget.Outside)?.Reason), ("$user", userId),
            ("$person", (rule.Target as RuleTarget.Deposit)?.Person),
            ("$party", (rule.Target as RuleTarget.Bill)?.PartyKey),
            ("$lowest", rule.Amounts is { } from ? Cents(from.Lowest) : null),
            ("$highest", rule.Amounts is { } to ? Cents(to.Highest) : null));
        foreach (var line in (rule.Target as RuleTarget.Lines)?.Ids.Distinct() ?? [])
            Insert(connection, transaction, "INSERT INTO rule_line(rule_id, line_id) VALUES ($rule, $line)",
                ("$rule", id), ("$line", line));

        return id;
    }

    internal static ReplacedRule Keep(SqliteConnection connection, SqliteTransaction transaction, Rule rule)
    {
        using var command = Command(connection, transaction, "SELECT user_id, created_at FROM rule WHERE id = $id",
            ("$id", rule.Id));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new ReplacedRule(rule, reader.GetString(0), reader.GetString(1));
    }

    internal static void Restore(SqliteConnection connection, SqliteTransaction transaction, ReplacedRule old) =>
        Add(connection, transaction, old.Rule, old.UserId, old.Rule.Id, old.CreatedAt);

    private static ILookup<long, long> Lines(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction, "SELECT rule_id, line_id FROM rule_line ORDER BY rule_id, line_id");
        using var reader = command.ExecuteReader();
        var lines = new List<(long Rule, long Line)>();
        while (reader.Read())
            lines.Add((reader.GetInt64(0), reader.GetInt64(1)));

        return lines.ToLookup(line => line.Rule, line => line.Line);
    }

    private static string? Optional(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);
}
