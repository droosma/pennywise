using System.Globalization;

namespace Pennywise.Data;

public sealed class SignedOutSessions(Database database)
{
    private const string Format = "yyyy-MM-ddTHH:mm:ssZ";

    private readonly Lock _lock = new();
    private HashSet<string>? _sessions;

    public bool Contains(string session)
    {
        lock (_lock)
            return Sessions().Contains(session);
    }

    public void Add(string session, DateTimeOffset until, DateTimeOffset now)
    {
        lock (_lock)
        {
            var sessions = Sessions();
            using var connection = database.Open();
            using var command = Sql.Command(
                connection,
                null,
                "DELETE FROM signed_out WHERE until < $now; " +
                "INSERT INTO signed_out(session, until) VALUES ($session, $until) ON CONFLICT(session) DO NOTHING",
                ("$session", session),
                ("$until", Text(until)),
                ("$now", Text(now)));
            command.ExecuteNonQuery();
            sessions.Add(session);
        }
    }

    private HashSet<string> Sessions()
    {
        if (_sessions is not null)
            return _sessions;

        using var connection = database.Open();
        using var command = Sql.Command(connection, null, "SELECT session FROM signed_out");
        using var reader = command.ExecuteReader();
        var sessions = new HashSet<string>();
        while (reader.Read())
            sessions.Add(reader.GetString(0));

        return _sessions = sessions;
    }

    private static string Text(DateTimeOffset at) => at.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);
}
