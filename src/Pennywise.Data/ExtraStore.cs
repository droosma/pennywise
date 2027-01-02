using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record NewExtraMove(long LineId, long? ToLineId, long? FromAccountId, long? ToAccountId, decimal Amount);

public sealed class ExtraStore(Database database)
{
    public event Action? Written;

    public IReadOnlyList<ExtraMove> All()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT id, step, date, line_id, to_line_id, from_account_id, to_account_id, cents, user_id, note, " +
            "waits_from, done, undone_on, undone_by FROM extra_move ORDER BY id");
        using var reader = command.ExecuteReader();
        var moves = new List<ExtraMove>();
        while (reader.Read())
            moves.Add(new ExtraMove(
                reader.GetInt64(0), reader.GetInt64(1), Date(reader, 2)!.Value, reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6), Euros(reader.GetInt64(7)), reader.GetString(8),
                reader.GetString(9), Date(reader, 10)!.Value, reader.GetInt64(11) != 0, Date(reader, 12),
                reader.IsDBNull(13) ? null : reader.GetString(13)));

        return moves;
    }

    public long Revision
    {
        get
        {
            using var connection = database.Open();
            using var command = Command(connection, null, "SELECT COALESCE(MAX(id), 0) FROM extra_move");
            return (long)command.ExecuteScalar()!;
        }
    }

    public long Add(IReadOnlyList<NewExtraMove> moves, DateOnly date, string userId, string note, long seen)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var revision = Command(connection, transaction, "SELECT COALESCE(MAX(id), 0) FROM extra_move");
        if ((long)revision.ExecuteScalar()! != seen)
            throw new ChangedMeanwhileException();

        using var next = Command(connection, transaction, "SELECT COALESCE(MAX(step), 0) + 1 FROM extra_move");
        var step = (long)next.ExecuteScalar()!;
        foreach (var move in moves)
        {
            using var insert = Command(connection, transaction,
                "INSERT INTO extra_move(step, date, line_id, to_line_id, from_account_id, to_account_id, cents, user_id, " +
                "made_at, note, waits_from) VALUES ($step, $date, $line, $to, $from, $account, $cents, $user, " +
                "strftime('%Y-%m-%dT%H:%M:%SZ', 'now'), $note, $date)",
                ("$step", step), ("$date", Text(date)), ("$line", move.LineId), ("$to", move.ToLineId),
                ("$from", move.FromAccountId), ("$account", move.ToAccountId), ("$cents", Cents(move.Amount)),
                ("$user", userId), ("$note", note));
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        Written?.Invoke();
        return step;
    }

    public bool Undo(IReadOnlyList<long> ids, DateOnly date, string userId) => Change(ids,
        "UPDATE extra_move SET undone_on = $date, undone_by = $user WHERE id = $id AND undone_on IS NULL",
        ("$date", Text(date)), ("$user", userId));

    public bool KeepWaiting(IReadOnlyList<long> ids, DateOnly date) => Change(ids,
        "UPDATE extra_move SET waits_from = $date WHERE id = $id AND undone_on IS NULL", ("$date", Text(date)));

    public bool MarkDone(IReadOnlyList<long> ids) => Change(ids,
        "UPDATE extra_move SET done = 1 WHERE id = $id AND undone_on IS NULL");

    private bool Change(IReadOnlyList<long> ids, string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var changed = 0;
        foreach (var id in ids)
        {
            using var command = Command(connection, transaction, sql, [.. parameters, ("$id", id)]);
            changed += command.ExecuteNonQuery();
        }

        transaction.Commit();
        if (changed > 0)
            Written?.Invoke();
        return changed > 0;
    }
}
