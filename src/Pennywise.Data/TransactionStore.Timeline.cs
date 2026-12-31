using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed partial class TransactionStore
{
    public IReadOnlySet<long> HiddenOnTimeline(string userId)
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT account_id FROM timeline_hidden WHERE user_id = $user",
            ("$user", userId));
        using var reader = command.ExecuteReader();
        var hidden = new HashSet<long>();
        while (reader.Read())
            hidden.Add(reader.GetInt64(0));

        return hidden;
    }

    public void HideOnTimeline(string userId, IReadOnlyList<long> accountIds)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM timeline_hidden WHERE user_id = $user", ("$user", userId));
        foreach (var account in accountIds)
            Execute(connection, transaction, "INSERT INTO timeline_hidden(user_id, account_id) VALUES ($user, $account)",
                ("$user", userId), ("$account", account));
        transaction.Commit();
    }
}
