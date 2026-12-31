using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed partial class TransactionStore
{
    public event Action? PurposeChanged;

    public IReadOnlyList<AccountPurpose> Purposes()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return ReadPurposes(connection, transaction);
    }

    public void SetPurpose(long accountId, AccountPurpose? purpose, string userId)
    {
        Write((connection, transaction) =>
        {
            UnplaceAccount(connection, transaction, accountId);
            DeletePurpose(connection, transaction, accountId);
            if (purpose is null)
                return accountId;

            var lines = purpose.LineIds.Distinct().ToList();
            Insert(connection, transaction,
                "INSERT INTO account_purpose(account_id, shops, user_id, answered_at) " +
                "VALUES ($account, $shops, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
                ("$account", accountId), ("$shops", nameof(ShopsAnswer.Unanswered)), ("$user", userId));
            foreach (var line in lines)
                Insert(connection, transaction, "INSERT INTO account_line(account_id, line_id) VALUES ($account, $line)",
                    ("$account", accountId), ("$line", line));
            SetShops(connection, transaction, accountId, purpose.Shops, userId);

            return accountId;
        });
        PurposeChanged?.Invoke();
    }

    public void AnswerShops(long accountId, ShopsAnswer shops, string userId)
    {
        Write((connection, transaction) =>
        {
            if (shops != ShopsAnswer.All)
                UnplaceAccount(connection, transaction, accountId);
            SetShops(connection, transaction, accountId, shops, userId);
            return accountId;
        });
        PurposeChanged?.Invoke();
    }

    public IReadOnlyDictionary<long, Placement> PlaceForAccounts(IReadOnlyList<BudgetLine> lines, long? billsAccount)
    {
        if (Purposes().All(purpose => purpose.Shops != ShopsAnswer.All))
            return new Dictionary<long, Placement>();

        return Write<IReadOnlyDictionary<long, Placement>>((connection, transaction) =>
        {
            var placed = new Dictionary<long, Placement>();
            var rules = RuleStore.All(connection, transaction);
            var own = ReadAccounts(connection, transaction);
            foreach (var purpose in AccountPurposes.Active(ReadPurposes(connection, transaction), own, billsAccount))
            {
                if (purpose is not { Shops: ShopsAnswer.All, LineIds: [var line] })
                    continue;

                using var user = Command(connection, transaction,
                    "SELECT user_id FROM account_purpose WHERE account_id = $id", ("$id", purpose.AccountId));
                var userId = (string)user.ExecuteScalar()!;
                var open = Transactions(connection, transaction,
                    "WHERE NOT EXISTS (SELECT 1 FROM allocation WHERE transaction_id = t.id) ");
                foreach (var stored in open.Where(stored => stored.AccountId == purpose.AccountId
                    && Rules.Match(stored.Transaction, own, rules) is null
                    && Rules.Running([line], lines, stored.Transaction.Date) is not null))
                {
                    var placement = new Placement.OnLines([(line, stored.Transaction.Amount)]);
                    Place(connection, transaction, stored.Id, placement, new PlacedBy.Person(userId));
                    Insert(connection, transaction, "INSERT INTO account_placed(transaction_id) VALUES ($id)", ("$id", stored.Id));
                    placed.Add(stored.Id, placement);
                }
            }

            return placed;
        });
    }

    private static void SetShops(SqliteConnection connection, SqliteTransaction transaction, long accountId,
        ShopsAnswer shops, string userId)
    {
        using var lines = Command(connection, transaction,
            "SELECT count(*) FROM account_line WHERE account_id = $id", ("$id", accountId));
        if (shops == ShopsAnswer.All && (long)lines.ExecuteScalar()! != 1)
            throw new ArgumentException("All payments go to a line only when the account has one line.", nameof(shops));

        Execute(connection, transaction,
            "UPDATE account_purpose SET shops = $shops, user_id = $user, answered_at = strftime('%Y-%m-%dT%H:%M:%SZ', 'now') " +
            "WHERE account_id = $id", ("$shops", shops.ToString()), ("$user", userId), ("$id", accountId));
    }

    private static void UnplaceAccount(SqliteConnection connection, SqliteTransaction transaction, long accountId)
    {
        const string Placed =
            "SELECT p.transaction_id FROM account_placed p JOIN bank_transaction t ON t.id = p.transaction_id " +
            "WHERE t.account_id = $account";
        SettlementStore.TakeApartAll(connection, transaction, Placed, ("$account", accountId));
        foreach (var id in Ids(connection, transaction, Placed, ("$account", accountId)))
            Unplace(connection, transaction, id);
    }

    private static void DeletePurpose(SqliteConnection connection, SqliteTransaction transaction, long accountId)
    {
        Execute(connection, transaction, "DELETE FROM account_line WHERE account_id = $id", ("$id", accountId));
        Execute(connection, transaction, "DELETE FROM account_purpose WHERE account_id = $id", ("$id", accountId));
    }

    private static List<AccountPurpose> ReadPurposes(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT p.account_id, p.shops, l.line_id FROM account_purpose p " +
            "LEFT JOIN account_line l ON l.account_id = p.account_id ORDER BY p.account_id, l.line_id");
        using var reader = command.ExecuteReader();
        var rows = new List<(long Account, ShopsAnswer Shops, long? Line)>();
        while (reader.Read())
            rows.Add((reader.GetInt64(0), Enum.Parse<ShopsAnswer>(reader.GetString(1)),
                reader.IsDBNull(2) ? null : reader.GetInt64(2)));

        return rows.GroupBy(row => (row.Account, row.Shops))
            .Select(account => new AccountPurpose(account.Key.Account,
                account.Select(row => row.Line).OfType<long>().ToList(), account.Key.Shops))
            .ToList();
    }
}
