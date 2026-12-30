using System.Globalization;

namespace Pennywise.Data;

public sealed record User(string Id, string Name, string? Person);

public sealed class PersonTakenException(User holder) : Exception("Another user is this person.")
{
    public User Holder { get; } = holder;
}

public sealed class Users(Database database)
{
    private const string PersonsQuery =
        "SELECT owner AS person FROM budget_line WHERE owner <> 'joint' " +
        "UNION SELECT owner FROM income WHERE owner <> 'joint' " +
        "UNION SELECT person FROM app_user WHERE person IS NOT NULL";

    private const string UnderOwnSignInName =
        "owner = (SELECT name FROM app_user WHERE id = $id) AND owner NOT IN ('joint', '') " +
        $"AND owner NOT IN ({PersonsQuery}) AND (SELECT count(*) FROM app_user WHERE name = account.owner) = 1";

    public IReadOnlyList<User> All() => Read("SELECT id, name, person FROM app_user ORDER BY id");

    public User? Find(string id) =>
        Read("SELECT id, name, person FROM app_user WHERE id = $id", ("$id", id)).SingleOrDefault();

    public IReadOnlyList<string> Persons()
    {
        using var connection = database.Open();
        using var command = Sql.Command(connection, null, $"{PersonsQuery} ORDER BY person");
        using var reader = command.ExecuteReader();
        var persons = new List<string>();
        while (reader.Read())
            persons.Add(reader.GetString(0));

        return persons;
    }

    public void SetPerson(string id, string person)
    {
        if (All().FirstOrDefault(user => user.Person == person && user.Id != id) is { } holder)
            throw new PersonTakenException(holder);

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = Sql.Command(connection, transaction,
            "UPDATE account SET owner = $person WHERE EXISTS (SELECT 1 FROM app_user WHERE id = $id) " +
            $"AND (owner = $id OR ({UnderOwnSignInName})); " +
            "UPDATE app_user SET person = $person WHERE id = $id",
            ("$id", id), ("$person", person));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Add(string id, string name, DateTimeOffset addedAt) =>
        Execute(
            "INSERT INTO app_user(id, name, added_at) VALUES ($id, $name, $added_at) ON CONFLICT(id) DO NOTHING",
            ("$id", id),
            ("$name", name),
            ("$added_at", addedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));

    public void Remove(string id) => Execute("DELETE FROM app_user WHERE id = $id", ("$id", id));

    public void Rename(string id, string name)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = Sql.Command(connection, transaction,
            "UPDATE account SET owner = $name WHERE $name NOT IN ('joint', '') " +
            $"AND (SELECT person FROM app_user WHERE id = $id) IS NULL AND {UnderOwnSignInName}; " +
            "UPDATE app_user SET name = $name WHERE id = $id",
            ("$id", id), ("$name", name));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private List<User> Read(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = Sql.Command(connection, null, sql, parameters);
        using var reader = command.ExecuteReader();
        var users = new List<User>();
        while (reader.Read())
            users.Add(new User(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));

        return users;
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = Sql.Command(connection, null, sql, parameters);
        command.ExecuteNonQuery();
    }
}
