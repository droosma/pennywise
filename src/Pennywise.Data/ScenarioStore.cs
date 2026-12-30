using System.Globalization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record Scenario(long Id, string Name, DateOnly Start, Savings Savings,
    IReadOnlyList<IncomePeriod> Incomes, IReadOnlyList<OneOff> OneOffs, IReadOnlyList<Cut> Cuts);

public sealed class ScenarioStore(Database database, TimeProvider time)
{
    private const string IncomeName = "Income";

    public IReadOnlyList<Scenario> All()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var incomes = Parts(connection, transaction,
            "SELECT scenario_id, owner, name, cents, from_date, up_to FROM scenario_income ORDER BY id",
            reader => new IncomePeriod(reader.GetString(1), reader.GetString(2), Euros(reader.GetInt64(3)),
                Date(reader, 4)!.Value, Date(reader, 5)));
        var oneOffs = Parts(connection, transaction,
            "SELECT scenario_id, name, cents, month FROM scenario_one_off ORDER BY id",
            reader => new OneOff(reader.GetString(1), Euros(reader.GetInt64(2)), Date(reader, 3)!.Value));
        var cuts = Parts(connection, transaction,
            "SELECT scenario_id, line_id, kind, cents, from_date FROM scenario_cut ORDER BY line_id",
            reader => new Cut(reader.GetInt64(1), Enum.Parse<CutKind>(reader.GetString(2)),
                reader.IsDBNull(3) ? null : Euros(reader.GetInt64(3)), Date(reader, 4)!.Value));

        using var command = Command(connection, transaction,
            "SELECT id, name, start, savings_cents, keep_cents FROM scenario ORDER BY id");
        using var reader = command.ExecuteReader();
        var scenarios = new List<Scenario>();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            scenarios.Add(new Scenario(id, reader.GetString(1), Date(reader, 2)!.Value,
                new Savings(Euros(reader.GetInt64(3)), Euros(reader.GetInt64(4))),
                incomes[id].ToList(), oneOffs[id].ToList(), cuts[id].ToList()));
        }

        return scenarios;
    }

    public long Add(string name, DateOnly start, string userId) => Write((connection, transaction) =>
    {
        CheckName(connection, transaction, name, null);
        var id = Insert(connection, transaction,
            "INSERT INTO scenario(name, start, savings_cents, keep_cents, user_id, saved_at) " +
            "VALUES ($name, $start, 0, 0, $user, $at)",
            ("$name", name), ("$start", Text(start)), ("$user", userId), ("$at", Now()));
        foreach (var income in OpenIncomes(BudgetStore.ReadIncomes(connection, transaction), start))
            InsertIncome(connection, transaction, id, income);

        return id;
    });

    public long Copy(long id, string name, string userId) => Write((connection, transaction) =>
    {
        CheckExists(connection, transaction, id);
        CheckName(connection, transaction, name, null);
        var copy = Insert(connection, transaction,
            "INSERT INTO scenario(name, start, savings_cents, keep_cents, user_id, saved_at) " +
            "SELECT $name, start, savings_cents, keep_cents, $user, $at FROM scenario WHERE id = $id",
            ("$name", name), ("$user", userId), ("$at", Now()), ("$id", id));
        foreach (var sql in new[]
        {
            "INSERT INTO scenario_income(scenario_id, owner, name, cents, from_date, up_to) " +
            "SELECT $copy, owner, name, cents, from_date, up_to FROM scenario_income WHERE scenario_id = $id ORDER BY id",
            "INSERT INTO scenario_one_off(scenario_id, name, cents, month) " +
            "SELECT $copy, name, cents, month FROM scenario_one_off WHERE scenario_id = $id ORDER BY id",
            "INSERT INTO scenario_cut(scenario_id, line_id, kind, cents, from_date) " +
            "SELECT $copy, line_id, kind, cents, from_date FROM scenario_cut WHERE scenario_id = $id",
        })
            Execute(connection, transaction, sql, ("$copy", copy), ("$id", id));

        return copy;
    });

    public void Save(Scenario scenario, string userId) => Write((connection, transaction) =>
    {
        var id = scenario.Id;
        CheckExists(connection, transaction, id);
        CheckName(connection, transaction, scenario.Name, id);
        Execute(connection, transaction,
            "UPDATE scenario SET name = $name, start = $start, savings_cents = $savings, keep_cents = $keep, " +
            "user_id = $user, saved_at = $at WHERE id = $id",
            ("$name", scenario.Name), ("$start", Text(scenario.Start)), ("$savings", Cents(scenario.Savings.Amount)),
            ("$keep", Cents(scenario.Savings.KeepAtLeast)), ("$user", userId), ("$at", Now()), ("$id", id));
        foreach (var table in new[] { "scenario_income", "scenario_one_off", "scenario_cut" })
            Execute(connection, transaction, $"DELETE FROM {table} WHERE scenario_id = $id", ("$id", id));

        foreach (var income in scenario.Incomes)
            InsertIncome(connection, transaction, id, income);
        foreach (var oneOff in scenario.OneOffs)
            Execute(connection, transaction,
                "INSERT INTO scenario_one_off(scenario_id, name, cents, month) VALUES ($id, $name, $cents, $month)",
                ("$id", id), ("$name", oneOff.Name), ("$cents", Cents(oneOff.Amount)), ("$month", Text(oneOff.Month)));
        foreach (var cut in scenario.Cuts)
            Execute(connection, transaction,
                "INSERT INTO scenario_cut(scenario_id, line_id, kind, cents, from_date) " +
                "VALUES ($id, $line, $kind, $cents, $from)",
                ("$id", id), ("$line", cut.LineId), ("$kind", cut.Kind.ToString()),
                ("$cents", cut.PerMonth is { } perMonth ? Cents(perMonth) : null), ("$from", Text(cut.From)));

        return id;
    });

    public void Remove(long id) => Write((connection, transaction) =>
    {
        Execute(connection, transaction, "DELETE FROM scenario WHERE id = $id", ("$id", id));
        return id;
    });

    private static IEnumerable<IncomePeriod> OpenIncomes(IReadOnlyList<Income> incomes, DateOnly start)
    {
        var current = Shares.Current(incomes, start);
        var later = incomes
            .Where(income => current.All(other => other.Owner != income.Owner))
            .GroupBy(income => income.Owner)
            .Select(versions => Shares.Current(versions.ToList(), versions.Min(income => income.From!.Value)).Single())
            .OrderBy(income => income.Owner, StringComparer.Ordinal);

        return current.Concat(later).Select(income => new IncomePeriod(income.Owner, IncomeName, income.Amount,
            income.From > start ? income.From.Value : start, null));
    }

    private long Write(Func<SqliteConnection, SqliteTransaction, long> write)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var result = write(connection, transaction);
        transaction.Commit();
        return result;
    }

    private string Now() => time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static void CheckExists(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        using var command = Command(connection, transaction, "SELECT count(*) FROM scenario WHERE id = $id", ("$id", id));
        if ((long)command.ExecuteScalar()! == 0)
            throw new InvalidOperationException("This scenario does not exist any more.");
    }

    private static void CheckName(SqliteConnection connection, SqliteTransaction transaction, string name, long? own)
    {
        using var command = Command(connection, transaction,
            "SELECT name FROM scenario WHERE id IS NOT $own", ("$own", own));
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(0), name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"There is already a scenario named “{name}”. Choose another name.");
    }

    private static void InsertIncome(SqliteConnection connection, SqliteTransaction transaction, long id, IncomePeriod income) =>
        Execute(connection, transaction,
            "INSERT INTO scenario_income(scenario_id, owner, name, cents, from_date, up_to) " +
            "VALUES ($id, $owner, $name, $cents, $from, $upTo)",
            ("$id", id), ("$owner", income.Owner), ("$name", income.Name), ("$cents", Cents(income.PerMonth)),
            ("$from", Text(income.From)), ("$upTo", Text(income.UpTo)));

    private static ILookup<long, T> Parts<T>(SqliteConnection connection, SqliteTransaction transaction, string sql,
        Func<SqliteDataReader, T> read)
    {
        using var command = Command(connection, transaction, sql);
        using var reader = command.ExecuteReader();
        var parts = new List<(long Scenario, T Part)>();
        while (reader.Read())
            parts.Add((reader.GetInt64(0), read(reader)));

        return parts.ToLookup(part => part.Scenario, part => part.Part);
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }
}
