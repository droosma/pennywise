using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data;

public sealed record NewLine(string Owner, string Group, string Name, string? Part, LineKind Kind, AmountVersion Amount);

public enum ChangeKind { LineAdded, AmountChanged, LineStopped, LineRenamed, IncomeAdded }

public sealed record ChangeValue(
    string? Owner = null, string? Group = null, string? Name = null, string? Part = null,
    decimal? Amount = null, Rhythm? Rhythm = null, DateOnly? From = null);

public sealed record Change(long Id, DateTimeOffset At, string UserId, ChangeKind Kind, long? LineId,
    ChangeValue? Old, ChangeValue? New, string? Note);

public sealed class BudgetStore(Database database, TimeProvider time)
{
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public IReadOnlyList<BudgetLine> Lines()
    {
        using var connection = database.Open();
        return ReadLines(connection, null);
    }

    public long AddLine(NewLine line, string userId) => Write((connection, transaction) =>
    {
        var id = Insert(connection, transaction,
            "INSERT INTO budget_line(owner, group_name, name, part, kind) VALUES ($owner, $group, $name, $part, $kind)",
            ("$owner", line.Owner), ("$group", line.Group), ("$name", line.Name), ("$part", line.Part),
            ("$kind", line.Kind.ToString()));
        InsertVersion(connection, transaction, id, line.Amount);
        Record(connection, transaction, userId, ChangeKind.LineAdded, id, null,
            Value(line.Amount) with { Owner = line.Owner, Group = line.Group, Name = line.Name, Part = line.Part });
        return id;
    });

    public void ChangeAmount(long lineId, AmountVersion version, string? note, string userId) => Write((connection, transaction) =>
    {
        var line = Line(connection, transaction, lineId);
        if (version.From >= line.StoppedFrom)
            throw new InvalidOperationException(
                $"Budget line {lineId} is stopped from {Text(line.StoppedFrom)}. A new amount must start before that date.");

        var old = line.On(version.From ?? DateOnly.MinValue);
        InsertVersion(connection, transaction, lineId, version);
        Record(connection, transaction, userId, ChangeKind.AmountChanged, lineId,
            old is null ? null : Value(old), Value(version), note);
        return lineId;
    });

    public void StopLine(long lineId, DateOnly from, string userId) => Write((connection, transaction) =>
    {
        var line = Line(connection, transaction, lineId);
        Insert(connection, transaction, "UPDATE budget_line SET stopped_from = $from WHERE id = $id",
            ("$from", Text(from)), ("$id", lineId));
        Record(connection, transaction, userId, ChangeKind.LineStopped, lineId,
            line.StoppedFrom is { } old ? new ChangeValue(From: old) : null, new ChangeValue(From: from));
        return lineId;
    });

    public void Rename(long lineId, string group, string name, string? part, string userId) => Write((connection, transaction) =>
    {
        var line = Line(connection, transaction, lineId);
        Insert(connection, transaction, "UPDATE budget_line SET group_name = $group, name = $name, part = $part WHERE id = $id",
            ("$group", group), ("$name", name), ("$part", part), ("$id", lineId));
        Record(connection, transaction, userId, ChangeKind.LineRenamed, lineId,
            new ChangeValue(Group: line.Group, Name: line.Name, Part: line.Part),
            new ChangeValue(Group: group, Name: name, Part: part));
        return lineId;
    });

    public IReadOnlyList<Income> Incomes()
    {
        using var connection = database.Open();
        return ReadIncomes(connection, null);
    }

    public void AddIncome(Income income, string userId) => Write((connection, transaction) =>
    {
        var date = income.From ?? DateOnly.MinValue;
        var old = ReadIncomes(connection, transaction)
            .Where(other => other.Owner == income.Owner && (other.From ?? DateOnly.MinValue) <= date)
            .OrderBy(other => other.From ?? DateOnly.MinValue)
            .LastOrDefault();
        var id = Insert(connection, transaction, "INSERT INTO income(owner, cents, from_date) VALUES ($owner, $cents, $from)",
            ("$owner", income.Owner), ("$cents", Cents(income.Amount)), ("$from", Text(income.From)));
        Record(connection, transaction, userId, ChangeKind.IncomeAdded, null,
            old is null ? null : Value(old), Value(income));
        return id;
    });

    public IReadOnlyList<Change> Changes()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT id, at, user_id, kind, line_id, old_value, new_value, note FROM budget_change ORDER BY id");
        using var reader = command.ExecuteReader();
        var changes = new List<Change>();
        while (reader.Read())
        {
            changes.Add(new Change(
                reader.GetInt64(0),
                DateTimeOffset.ParseExact(reader.GetString(1), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                reader.GetString(2),
                Enum.Parse<ChangeKind>(reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
                reader.IsDBNull(6) ? null : Parse(reader.GetString(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return changes;
    }

    private long Write(Func<SqliteConnection, SqliteTransaction, long> write)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var result = write(connection, transaction);
        transaction.Commit();
        return result;
    }

    private void Record(SqliteConnection connection, SqliteTransaction transaction, string userId, ChangeKind kind,
        long? lineId, ChangeValue? old, ChangeValue? @new, string? note = null) =>
        Insert(connection, transaction,
            "INSERT INTO budget_change(at, user_id, kind, line_id, old_value, new_value, note) " +
            "VALUES ($at, $user, $kind, $line, $old, $new, $note)",
            ("$at", time.GetUtcNow().UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture)),
            ("$user", userId), ("$kind", kind.ToString()), ("$line", lineId),
            ("$old", Serialize(old)), ("$new", Serialize(@new)), ("$note", note));

    private static void InsertVersion(SqliteConnection connection, SqliteTransaction transaction, long lineId, AmountVersion version) =>
        Insert(connection, transaction,
            "INSERT INTO amount_version(line_id, cents, months, weeks, from_date) VALUES ($line, $cents, $months, $weeks, $from)",
            ("$line", lineId), ("$cents", Cents(version.Amount)), ("$months", version.Rhythm.Months),
            ("$weeks", version.Rhythm.Weeks), ("$from", Text(version.From)));

    private static BudgetLine Line(SqliteConnection connection, SqliteTransaction transaction, long lineId) =>
        ReadLines(connection, transaction).SingleOrDefault(line => line.Id == lineId)
        ?? throw new ArgumentException($"There is no budget line {lineId}.", nameof(lineId));

    private static List<BudgetLine> ReadLines(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT l.id, l.owner, l.group_name, l.name, l.part, l.kind, l.stopped_from, v.cents, v.months, v.weeks, v.from_date " +
            "FROM budget_line l JOIN amount_version v ON v.line_id = l.id ORDER BY l.id, v.id");
        using var reader = command.ExecuteReader();
        var lines = new List<BudgetLine>();
        var versions = new List<AmountVersion>();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            if (lines.Count == 0 || lines[^1].Id != id)
            {
                versions = [];
                lines.Add(new BudgetLine(id, reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), Enum.Parse<LineKind>(reader.GetString(5)),
                    versions, Date(reader, 6)));
            }

            versions.Add(new AmountVersion(Euros(reader.GetInt64(7)), ToRhythm(reader.GetInt32(8), reader.GetInt32(9)), Date(reader, 10)));
        }

        return lines;
    }

    private static List<Income> ReadIncomes(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction, "SELECT owner, cents, from_date FROM income ORDER BY id");
        using var reader = command.ExecuteReader();
        var incomes = new List<Income>();
        while (reader.Read())
            incomes.Add(new Income(reader.GetString(0), Euros(reader.GetInt64(1)), Date(reader, 2)));

        return incomes;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        return command;
    }

    private static long Insert(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql + "; SELECT last_insert_rowid();", parameters);
        return (long)command.ExecuteScalar()!;
    }

    private static long Cents(decimal amount)
    {
        var cents = amount * 100;
        if (cents != decimal.Truncate(cents))
            throw new ArgumentException(
                $"€ {amount.ToString(CultureInfo.InvariantCulture)} is not a whole number of cents.", nameof(amount));

        return (long)cents;
    }

    private static decimal Euros(long cents) => cents / 100m;

    private static Rhythm ToRhythm(int months, int weeks) =>
        months > 0 ? Rhythm.EveryMonths(months) : Rhythm.EveryWeeks(weeks);

    private static string? Text(DateOnly? date) => date?.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static DateOnly? Date(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column)
            ? null
            : DateOnly.ParseExact(reader.GetString(column), DateFormat, CultureInfo.InvariantCulture);

    private static ChangeValue Value(AmountVersion version) =>
        new(Amount: version.Amount, Rhythm: version.Rhythm, From: version.From);

    private static ChangeValue Value(Income income) =>
        new(Owner: income.Owner, Amount: income.Amount, From: income.From);

    private static string? Serialize(ChangeValue? value) =>
        value is null
            ? null
            : JsonSerializer.Serialize(new StoredValue(value.Owner, value.Group, value.Name, value.Part,
                value.Amount is { } amount ? Cents(amount) : null, value.Rhythm?.Months, value.Rhythm?.Weeks, value.From), Json);

    private static ChangeValue Parse(string json)
    {
        var stored = JsonSerializer.Deserialize<StoredValue>(json, Json)!;
        return new ChangeValue(stored.Owner, stored.Group, stored.Name, stored.Part,
            stored.Cents is { } cents ? Euros(cents) : null,
            stored.Months is { } months && stored.Weeks is { } weeks ? ToRhythm(months, weeks) : null,
            stored.From);
    }

    private sealed record StoredValue(
        string? Owner, string? Group, string? Name, string? Part, long? Cents, int? Months, int? Weeks, DateOnly? From);
}
