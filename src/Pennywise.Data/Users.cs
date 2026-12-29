using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Pennywise.Data;

public sealed record AppUser(string Id, string Name);

public sealed class Users(Database database)
{
    public IReadOnlyList<AppUser> All() => Read("SELECT id, name FROM app_user ORDER BY id");

    public AppUser? Find(string id) =>
        Read("SELECT id, name FROM app_user WHERE id = $id", ("$id", id)).SingleOrDefault();

    public void Add(string id, string name, DateTimeOffset addedAt) =>
        Execute(
            "INSERT INTO app_user(id, name, added_at) VALUES ($id, $name, $added_at) ON CONFLICT(id) DO NOTHING",
            ("$id", id),
            ("$name", name),
            ("$added_at", addedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));

    public void Remove(string id) => Execute("DELETE FROM app_user WHERE id = $id", ("$id", id));

    public void Rename(string id, string name) =>
        Execute("UPDATE app_user SET name = $name WHERE id = $id", ("$id", id), ("$name", name));

    private List<AppUser> Read(string sql, params (string Name, string Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var users = new List<AppUser>();
        while (reader.Read())
            users.Add(new AppUser(reader.GetString(0), reader.GetString(1)));

        return users;
    }

    private void Execute(string sql, params (string Name, string Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, string Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);

        return command;
    }
}
