using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Pennywise.Data;

public static partial class Migrator
{
    internal sealed record Script(int Number, string Name, string Sql);

    public static IReadOnlyList<string> Run(Database database, TimeProvider? time = null) =>
        Run(database, Embedded(), time);

    internal static IReadOnlyList<string> Run(Database database, IReadOnlyList<Script> scripts, TimeProvider? time = null)
    {
        var applied = Applied(database);
        var known = scripts.Max(script => script.Number);
        if (applied.Count > 0 && applied.Max() > known)
            throw new InvalidOperationException(
                $"The database {database.Path} is at migration {applied.Max()}, but this version of Pennywise " +
                $"knows migrations up to {known}. Start a newer version of Pennywise. The database is not changed.");

        var pending = scripts.Where(script => !applied.Contains(script.Number)).OrderBy(script => script.Number).ToList();
        if (applied.Count > 0 && pending.Count > 0)
            CopyBefore(database, pending[0], (time ?? TimeProvider.System).GetLocalNow());

        var ran = new List<string>();
        using var connection = database.Open();
        foreach (var script in pending)
        {
            if (Apply(connection, script))
                ran.Add(script.Name);
        }

        return ran;
    }

    internal static IReadOnlyList<Script> Embedded()
    {
        var assembly = typeof(Migrator).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(resource => resource.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Select(resource =>
            {
                var match = ScriptName().Match(resource);
                if (!match.Success)
                    throw new InvalidOperationException($"Migration {resource} is not named NNNN_name.sql.");

                using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                return new Script(
                    int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture),
                    System.IO.Path.GetFileNameWithoutExtension(resource),
                    reader.ReadToEnd());
            })
            .OrderBy(script => script.Number)
            .ToList();
    }

    private static void CopyBefore(Database database, Script first, DateTimeOffset now)
    {
        var copies = Copies.Beside(database);
        try
        {
            copies.Make(string.Create(CultureInfo.InvariantCulture, $"before-{first.Number:0000}"), now);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new InvalidOperationException(
                $"Pennywise could not copy {database.Path} to {copies.Folder} before the update: {exception.Message} " +
                "The database is not changed. Make room on the disk or let Pennywise write in that folder, and start again.",
                exception);
        }
    }

    private static HashSet<int> Applied(Database database)
    {
        var applied = new HashSet<int>();
        if (!File.Exists(database.Path))
            return applied;

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database.Path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'migration'";
        if ((long)command.ExecuteScalar()! == 0)
            return applied;

        command.CommandText = "SELECT number FROM migration";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            applied.Add(reader.GetInt32(0));

        return applied;
    }

    internal static bool Apply(SqliteConnection connection, Script script)
    {
        try
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                "CREATE TABLE IF NOT EXISTS migration(number INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)";
            command.ExecuteNonQuery();

            command.CommandText = "SELECT count(*) FROM migration WHERE number = $number";
            command.Parameters.AddWithValue("$number", script.Number);
            if ((long)command.ExecuteScalar()! > 0)
                return false;

            command.CommandText = script.Sql;
            command.ExecuteNonQuery();

            command.CommandText =
                "INSERT INTO migration(number, name, applied_at) VALUES ($number, $name, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))";
            command.Parameters.AddWithValue("$name", script.Name);
            command.ExecuteNonQuery();
            transaction.Commit();
            return true;
        }
        catch (SqliteException exception)
        {
            throw new InvalidOperationException(
                $"Migration {script.Name} failed and is rolled back: {exception.Message}", exception);
        }
    }

    [GeneratedRegex(@"^(?<number>\d{4})_\w+\.sql$")]
    private static partial Regex ScriptName();
}
