using System.Globalization;
using System.Text.Json;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed class ProposalStore(Database database)
{
    public void Save(string groupKey, Proposal proposal, string model, DateTimeOffset at, long budget,
        string language)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "INSERT OR REPLACE INTO proposal(group_key, kind, line_ids, chance, reason, model, asked_at, budget, language) " +
            "VALUES ($key, $kind, $lines, $chance, $reason, $model, $at, $budget, $language)",
            ("$key", groupKey), ("$kind", proposal.Kind.ToString()), ("$lines", JsonSerializer.Serialize(proposal.LineIds)),
            ("$chance", proposal.Chance), ("$reason", proposal.Reason), ("$model", model),
            ("$at", at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            ("$budget", budget), ("$language", language));
        command.ExecuteNonQuery();
    }

    public IReadOnlyDictionary<string, Proposal> For(IReadOnlyList<string> groupKeys) =>
        Stored(groupKeys).ToDictionary(found => found.Key, found => found.Value.Proposal);

    public IReadOnlyDictionary<string, StoredProposal> Stored(IReadOnlyList<string> groupKeys)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT group_key, kind, line_ids, chance, reason, model, budget, language, declined FROM proposal " +
            "WHERE group_key IN (SELECT value FROM json_each($keys))",
            ("$keys", JsonSerializer.Serialize(groupKeys)));
        using var reader = command.ExecuteReader();
        var found = new Dictionary<string, StoredProposal>();
        while (reader.Read())
        {
            var proposal = new Proposal(Enum.Parse<ProposalKind>(reader.GetString(1)),
                JsonSerializer.Deserialize<List<long>>(reader.GetString(2))!, reader.GetInt32(3), reader.GetString(4));
            found.Add(reader.GetString(0), new StoredProposal(
                proposal, reader.GetString(5), reader.GetInt64(6), reader.GetString(7), reader.GetBoolean(8)));
        }

        return found;
    }

    public void Decline(IReadOnlyList<string> groupKeys)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "UPDATE proposal SET declined = 1 WHERE group_key IN (SELECT value FROM json_each($keys))",
            ("$keys", JsonSerializer.Serialize(groupKeys)));
        command.ExecuteNonQuery();
    }

    public void Allow(string groupKey)
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "UPDATE proposal SET declined = 0 WHERE group_key = $key",
            ("$key", groupKey));
        command.ExecuteNonQuery();
    }

    public void Forget(string groupKey)
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "DELETE FROM proposal WHERE group_key = $key", ("$key", groupKey));
        command.ExecuteNonQuery();
    }
}
