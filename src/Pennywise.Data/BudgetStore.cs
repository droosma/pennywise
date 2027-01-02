using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record NewLine(string Owner, string Group, string Name, string? Part, LineKind Kind, AmountVersion Amount,
    bool ThroughJoint = false);

public enum ChangeKind { LineAdded, AmountChanged, LineStopped, LineRenamed, IncomeAdded, LineCorrected, LineKept, MonthStartSet }

public sealed record NewName(long LineId, string Group, string Name);

public sealed record LineAnswer(long LineId, LineKind Kind, ReserveStart? There);

public sealed record ChangeValue(
    string? Owner = null, string? Group = null, string? Name = null, string? Part = null,
    decimal? Amount = null, Rhythm? Rhythm = null, DateOnly? From = null, LineKind? Kind = null, bool? ThroughJoint = null,
    int? Day = null);

public sealed record Change(long Id, DateTimeOffset At, string UserId, ChangeKind Kind, long? LineId,
    ChangeValue? Old, ChangeValue? New, string? Note, bool Undone = false, bool Calculated = false);

public sealed record KeptCalculation(long Id, AmountVersion Amount, ILineDetail Detail);

public sealed class ChangedMeanwhileException(long? lineId = null) : Exception("The budget changed after it was read.")
{
    public long? LineId => lineId;
}

public sealed class LineTakenException(BudgetLine line) : Exception("Another budget line took the place of this one.")
{
    public BudgetLine Line => line;
}

public sealed class BudgetStore(Database database, TimeProvider time)
{
    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static readonly JsonSerializerOptions DetailJson = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    private const string NotUndone =
        "NOT EXISTS (SELECT 1 FROM amount_change a WHERE a.version_id = v.id AND a.undone_by IS NOT NULL)";

    public event Action? Written;

    public IReadOnlyList<BudgetLine> Lines()
    {
        using var connection = database.Open();
        return ReadLines(connection, null);
    }

    public HouseholdMonths Calendar()
    {
        using var connection = database.Open();
        return ReadCalendar(connection, null);
    }

    internal static HouseholdMonths ReadCalendar(SqliteConnection connection, SqliteTransaction? transaction) =>
        MonthStart(connection, transaction) is var (day, _) ? new HouseholdMonths(day) : HouseholdMonths.Calendar;

    public long SetMonthStart(int day, string userId) => Write((connection, transaction) =>
        RecordMonthStart(connection, transaction, day, userId));

    public long UndoMonthStart(long change, string userId) => Write((connection, transaction) =>
    {
        if (MonthStart(connection, transaction) is not var (_, last) || last != change)
            throw new ChangedMeanwhileException();

        using var command = Command(connection, transaction, "SELECT old_value FROM budget_change WHERE id = $id", ("$id", change));
        return RecordMonthStart(connection, transaction, Parse((string)command.ExecuteScalar()!).Day!.Value, userId);
    });

    private long RecordMonthStart(SqliteConnection connection, SqliteTransaction transaction, int day, string userId)
    {
        var old = MonthStart(connection, transaction)?.Day ?? HouseholdMonths.Calendar.Day;
        return Record(connection, transaction, userId, ChangeKind.MonthStartSet, null,
            new ChangeValue(Day: old), new ChangeValue(Day: new HouseholdMonths(day).Day));
    }

    private static (int Day, long Change)? MonthStart(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT new_value, id FROM budget_change WHERE kind = $kind ORDER BY id DESC LIMIT 1",
            ("$kind", nameof(ChangeKind.MonthStartSet)));
        using var reader = command.ExecuteReader();
        return reader.Read() ? (Parse(reader.GetString(0)).Day!.Value, reader.GetInt64(1)) : null;
    }

    public IReadOnlySet<long> ToAsk()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT line_id FROM to_ask");
        using var reader = command.ExecuteReader();
        var lines = new HashSet<long>();
        while (reader.Read())
            lines.Add(reader.GetInt64(0));

        return lines;
    }

    public void Answer(IReadOnlyList<LineAnswer> answers, string userId, long seen) => Write((connection, transaction) =>
    {
        foreach (var (lineId, kind, there) in answers)
        {
            if (LastChange(connection, transaction, lineId) > seen)
                throw new ChangedMeanwhileException(lineId);

            var line = Line(connection, transaction, lineId);
            if (line.Kind != kind)
            {
                Insert(connection, transaction, "UPDATE budget_line SET kind = $kind WHERE id = $id",
                    ("$kind", kind.ToString()), ("$id", lineId));
                Record(connection, transaction, userId, ChangeKind.LineCorrected, lineId,
                    new ChangeValue(Kind: line.Kind), new ChangeValue(Kind: kind));
            }

            if (there is not null)
                Insert(connection, transaction,
                    "INSERT INTO reserve_start(line_id, date, cents) VALUES ($line, $date, $cents) " +
                    "ON CONFLICT(line_id, date) DO UPDATE SET cents = $cents",
                    ("$line", lineId), ("$date", Text(there.Date)), ("$cents", Cents(there.Amount)));
            Insert(connection, transaction, "DELETE FROM to_ask WHERE line_id = $id", ("$id", lineId));
        }

        return answers.Count;
    });

    public long LastLineAddedOrStopped()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT COALESCE(MAX(id), 0) FROM budget_change WHERE kind IN ($added, $stopped, $kept)",
            ("$added", nameof(ChangeKind.LineAdded)), ("$stopped", nameof(ChangeKind.LineStopped)),
            ("$kept", nameof(ChangeKind.LineKept)));
        return (long)command.ExecuteScalar()!;
    }

    public long AddLine(NewLine line, string userId, string? note = null, long? seen = null) => Write((connection, transaction) =>
    {
        if (seen is { } after && Repeated(connection, transaction, line, userId, after) is { } existing)
            return existing;

        return InsertLine(connection, transaction, line, userId, note);
    });

    public bool FillEmpty(IReadOnlyList<NewLine> lines, IReadOnlyList<Income> incomes, string userId) => Write((connection, transaction) =>
    {
        if (ReadLines(connection, transaction).Count > 0 || ReadIncomes(connection, transaction).Count > 0)
            return 0;

        foreach (var line in lines)
            InsertLine(connection, transaction, line, userId);
        foreach (var income in incomes)
            InsertIncome(connection, transaction, income, userId);
        return 1;
    }) == 1;

    public void ChangeAmount(long lineId, AmountVersion version, string? note, string userId) => Write((connection, transaction) =>
    {
        ChangeAmount(connection, transaction, lineId, version, note, userId);
        return lineId;
    });

    public long UseCalculation(long lineId, Calculation calculation, Rhythm rhythm, DateOnly from, string userId,
        long? seen = null)
    {
        var version = new AmountVersion(calculation.For(rhythm, from.Year), rhythm, from);
        return Write((connection, transaction) =>
        {
            if (seen is { } expected)
                CheckSeen(connection, transaction, lineId, expected);
            var change = ChangeAmount(connection, transaction, lineId, version, null, userId);
            Insert(connection, transaction,
                "INSERT INTO calculation(version_id, type, version, data) " +
                "SELECT version_id, $type, $version, $data FROM amount_change WHERE change_id = $change",
                ("$type", calculation.Type), ("$version", calculation.Version), ("$change", change),
                ("$data", JsonSerializer.Serialize(new StoredCalculation(calculation.Rows, calculation.Shared), DetailJson)));
            return change;
        });
    }

    public ILineDetail? CalculationOf(long lineId, DateOnly date) => Detail(
        "SELECT c.type, c.version, c.data FROM amount_version v " +
        "JOIN budget_line l ON l.id = v.line_id LEFT JOIN calculation c ON c.version_id = v.id " +
        "WHERE v.line_id = $line AND (v.from_date IS NULL OR v.from_date <= $date) " +
        "AND (l.stopped_from IS NULL OR $date < l.stopped_from) AND " + NotUndone +
        " ORDER BY v.from_date DESC, v.id DESC LIMIT 1",
        ("$line", lineId), ("$date", Text(date)));

    public ILineDetail? LastCalculationOf(long lineId) => Detail(
        "SELECT c.type, c.version, c.data FROM amount_version v JOIN calculation c ON c.version_id = v.id " +
        "WHERE v.line_id = $line AND " + NotUndone + " ORDER BY v.from_date DESC, v.id DESC LIMIT 1",
        ("$line", lineId));

    public IReadOnlyList<KeptCalculation> CalculationsOf(long lineId)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT v.id, v.cents, v.months, v.weeks, v.from_date, c.type, c.version, c.data " +
            "FROM amount_version v JOIN calculation c ON c.version_id = v.id " +
            "WHERE v.line_id = $line AND " + NotUndone + " ORDER BY v.from_date DESC, v.id DESC", ("$line", lineId));
        using var reader = command.ExecuteReader();
        var kept = new List<KeptCalculation>();
        while (reader.Read())
        {
            kept.Add(new KeptCalculation(reader.GetInt64(0),
                new AmountVersion(Euros(reader.GetInt64(1)), ToRhythm(reader.GetInt32(2), reader.GetInt32(3)), Date(reader, 4)),
                Open(reader.GetString(5), reader.GetInt32(6), reader.GetString(7))));
        }

        return kept;
    }

    public IReadOnlySet<long> CalculatedLines(DateOnly date)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT v.line_id, c.type, c.version, c.data FROM amount_version v " +
            "LEFT JOIN calculation c ON c.version_id = v.id " +
            "WHERE (v.from_date IS NULL OR v.from_date <= $date) AND " + NotUndone +
            " ORDER BY v.line_id, v.from_date, v.id", ("$date", Text(date)));
        using var reader = command.ExecuteReader();
        var lines = new HashSet<long>();
        while (reader.Read())
        {
            if (!reader.IsDBNull(1) && Open(reader.GetString(1), reader.GetInt32(2), reader.GetString(3)) is Calculation)
                lines.Add(reader.GetInt64(0));
            else
                lines.Remove(reader.GetInt64(0));
        }

        return lines;
    }

    public DateOnly? TypedSince(long lineId)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT v.from_date, c.version_id FROM amount_version v " +
            "LEFT JOIN calculation c ON c.version_id = v.id " +
            "WHERE v.line_id = $line AND " + NotUndone + " ORDER BY v.from_date, v.id", ("$line", lineId));
        using var reader = command.ExecuteReader();
        var calculated = false;
        DateOnly? since = null;
        while (reader.Read())
        {
            if (!reader.IsDBNull(1))
                (calculated, since) = (true, null);
            else if (calculated)
                since ??= Date(reader, 0);
        }

        return since;
    }

    private ILineDetail? Detail(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = Command(connection, null, sql, parameters);
        using var reader = command.ExecuteReader();
        return reader.Read() && !reader.IsDBNull(0)
            ? Open(reader.GetString(0), reader.GetInt32(1), reader.GetString(2))
            : null;
    }

    private static ILineDetail Open(string type, int version, string data)
    {
        var unknown = new UnknownDetail(type, version, data);
        var empty = new Calculation([], new Dictionary<string, decimal>());
        if (type != empty.Type || version != empty.Version)
            return unknown;

        try
        {
            return JsonSerializer.Deserialize<StoredCalculation>(data, DetailJson) is { } stored
                && stored.Rows.All(row => row is not null)
                    ? new Calculation(stored.Rows, stored.Shared)
                    : unknown;
        }
        catch (JsonException)
        {
            return unknown;
        }
    }

    public IReadOnlyList<long> ChangeAmounts(IReadOnlyList<long> lineIds, IReadOnlyList<long> leftOut, AmountVersion? version,
        string userId, long seen, IReadOnlyList<NewName>? names = null)
    {
        var changes = new List<long>();
        Write((connection, transaction) =>
        {
            names ??= [];
            foreach (var lineId in names.Select(name => name.LineId).Union(lineIds))
            {
                if (LastChange(connection, transaction, lineId) > seen)
                    throw new ChangedMeanwhileException(lineId);
            }

            foreach (var (lineId, group, name) in names)
                changes.Add(Rename(connection, transaction, lineId, group, name, Line(connection, transaction, lineId).Part,
                    userId, null));
            foreach (var lineId in lineIds)
                changes.Add(ChangeAmount(connection, transaction, lineId, version!, null, userId));

            foreach (var lineId in lineIds)
            {
                foreach (var other in lineIds.Where(other => other != lineId))
                    Remember(connection, transaction, lineId, other, true);
                foreach (var other in leftOut)
                {
                    Remember(connection, transaction, lineId, other, false);
                    Remember(connection, transaction, other, lineId, false);
                }
            }

            return changes.Count;
        });
        return changes;
    }

    public IReadOnlyList<long> ChangeEach(IReadOnlyList<NewAmount> amounts, string userId, long seen)
    {
        var changes = new List<long>();
        Write((connection, transaction) =>
        {
            foreach (var (lineId, version) in amounts)
            {
                if (LastChange(connection, transaction, lineId) > seen)
                    throw new ChangedMeanwhileException(lineId);
                changes.Add(ChangeAmount(connection, transaction, lineId, version, null, userId));
            }

            return changes.Count;
        });
        return changes;
    }

    public IReadOnlyList<long> Undo(IReadOnlyList<long> changeIds, string userId)
    {
        var all = Changes().ToDictionary(change => change.Id);
        var changes = new List<long>();
        Write((connection, transaction) =>
        {
            var undone = changeIds.Select(id =>
                all.TryGetValue(id, out var change)
                    && change is { Kind: ChangeKind.AmountChanged or ChangeKind.LineRenamed, LineId: not null, Old: not null, New: not null }
                        ? change
                        : throw new ArgumentException($"Change {id} cannot be undone.", nameof(changeIds))).ToList();
            foreach (var saved in undone.GroupBy(change => change.LineId!.Value))
            {
                if (LastChange(connection, transaction, saved.Key) != saved.Max(change => change.Id))
                    throw new ChangedMeanwhileException(saved.Key);
            }

            var renamed = undone.Where(change => change.Kind == ChangeKind.LineRenamed).Select(change => change.LineId!.Value).ToHashSet();
            var others = ReadLines(connection, transaction).Where(other => !renamed.Contains(other.Id)).ToList();
            foreach (var change in undone)
            {
                var (id, line, old, now) = (change.Id, change.LineId!.Value, change.Old!, change.New!);
                changes.Add(change.Kind == ChangeKind.LineRenamed
                    ? RenameBack(connection, transaction, others, line, old, userId)
                    : AddedVersion(connection, transaction, id) is { } version
                        ? Withdraw(connection, transaction, id, version, line, now, old with { From = now.From }, userId)
                        : Restore(connection, transaction, id, line,
                            new AmountVersion(old.Amount!.Value, old.Rhythm!.Value, now.From), userId));
            }

            return changes.Count;
        });
        return changes;
    }

    private long RenameBack(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<BudgetLine> others,
        long lineId, ChangeValue old, string userId)
    {
        var back = Line(connection, transaction, lineId) with { Group = old.Group!, Name = old.Name!, Part = old.Part };
        var place = LineNames.Place(others, [back], Today);
        return Rename(connection, transaction, lineId, place.Group, place.Name, old.Part, userId, null);
    }

    private long Restore(SqliteConnection connection, SqliteTransaction transaction, long undoId, long lineId,
        AmountVersion version, string userId)
    {
        var change = ChangeAmount(connection, transaction, lineId, version, null, userId);
        Insert(connection, transaction,
            "INSERT INTO calculation(version_id, type, version, data) " +
            "SELECT added.version_id, c.type, c.version, c.data FROM amount_change added " +
            "JOIN amount_change withdrawn ON withdrawn.undone_by = $undo " +
            "JOIN calculation c ON c.version_id = withdrawn.version_id WHERE added.change_id = $change",
            ("$undo", undoId), ("$change", change));
        return change;
    }

    private static long? AddedVersion(SqliteConnection connection, SqliteTransaction transaction, long changeId)
    {
        using var command = Command(connection, transaction,
            "SELECT version_id FROM amount_change WHERE change_id = $change", ("$change", changeId));
        return (long?)command.ExecuteScalar();
    }

    private long Withdraw(SqliteConnection connection, SqliteTransaction transaction, long changeId, long versionId,
        long lineId, ChangeValue saved, ChangeValue restored, string userId)
    {
        var undo = Record(connection, transaction, userId, ChangeKind.AmountChanged, lineId, saved, restored);
        Insert(connection, transaction, "UPDATE amount_change SET undone_by = $undo WHERE change_id = $change AND version_id = $version",
            ("$undo", undo), ("$change", changeId), ("$version", versionId));
        return undo;
    }

    public IReadOnlyDictionary<(long Line, long Other), bool> ChangedTogether()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT line_id, other_id, ticked FROM amount_together");
        using var reader = command.ExecuteReader();
        var ticks = new Dictionary<(long, long), bool>();
        while (reader.Read())
            ticks[(reader.GetInt64(0), reader.GetInt64(1))] = reader.GetInt64(2) != 0;
        return ticks;
    }

    private static void Remember(SqliteConnection connection, SqliteTransaction transaction, long line, long other, bool ticked) =>
        Insert(connection, transaction,
            "INSERT OR REPLACE INTO amount_together(line_id, other_id, ticked) VALUES ($line, $other, $ticked)",
            ("$line", line), ("$other", other), ("$ticked", ticked ? 1 : 0));

    private static long LastChange(SqliteConnection connection, SqliteTransaction transaction, long lineId)
    {
        using var command = Command(connection, transaction,
            "SELECT COALESCE(MAX(id), 0) FROM budget_change WHERE line_id = $line", ("$line", lineId));
        return (long)command.ExecuteScalar()!;
    }

    public long? ChangeLine(long lineId, string group, string name, string? part, AmountVersion? amount, string? note,
        string userId, long seen, bool? throughJoint = null)
    {
        long? change = null;
        Write((connection, transaction) =>
        {
            CheckSeen(connection, transaction, lineId, seen);
            var line = Line(connection, transaction, lineId);
            if ((line.Group, line.Name, line.Part) != (group, name, part))
                Rename(connection, transaction, lineId, group, name, part, userId, note);
            if (throughJoint is { } through && through != line.ThroughJoint)
                MarkThroughJoint(connection, transaction, line, through, userId, note);
            if (amount is not null)
                change = ChangeAmount(connection, transaction, lineId, amount, note, userId);
            return lineId;
        });
        return change;
    }

    public void CorrectLine(long lineId, string owner, LineKind kind, string userId, string? note, long seen,
        LinePlace? place = null) =>
        Write((connection, transaction) =>
        {
            CheckSeen(connection, transaction, lineId, seen);
            var line = Line(connection, transaction, lineId);
            var newOwner = line.Owner != owner;
            var newKind = line.Kind != kind;
            if (!newOwner && !newKind)
                return lineId;

            if (place is not null && (place.Group, place.Name) != (line.Group, line.Name))
                Rename(connection, transaction, lineId, place.Group, place.Name, line.Part, userId, null);
            var unmarked = line.ThroughJoint && owner == BudgetView.Joint;
            Insert(connection, transaction,
                "UPDATE budget_line SET owner = $owner, kind = $kind, through_joint = $through WHERE id = $id",
                ("$owner", owner), ("$kind", kind.ToString()), ("$through", line.ThroughJoint && !unmarked ? 1 : 0),
                ("$id", lineId));
            if (newKind)
                Insert(connection, transaction, "DELETE FROM to_ask WHERE line_id = $id", ("$id", lineId));
            Record(connection, transaction, userId, ChangeKind.LineCorrected, lineId,
                new ChangeValue(Owner: newOwner ? line.Owner : null, Kind: newKind ? line.Kind : null,
                    ThroughJoint: unmarked ? true : null),
                new ChangeValue(Owner: newOwner ? owner : null, Kind: newKind ? kind : null,
                    ThroughJoint: unmarked ? false : null), note);
            return lineId;
        });

    public void StopLine(long lineId, DateOnly from, string userId, string? note = null, long? seen = null,
        LinePlace? place = null) =>
        Write((connection, transaction) =>
        {
            if (seen is { } expected)
                CheckSeen(connection, transaction, lineId, expected);
            var line = Line(connection, transaction, lineId);
            if (place is not null && (place.Group, place.Name) != (line.Group, line.Name))
                Rename(connection, transaction, lineId, place.Group, place.Name, line.Part, userId, null);
            Insert(connection, transaction, "UPDATE budget_line SET stopped_from = $from WHERE id = $id",
                ("$from", Text(from)), ("$id", lineId));
            Record(connection, transaction, userId, ChangeKind.LineStopped, lineId,
                line.StoppedFrom is { } old ? new ChangeValue(From: old) : null, new ChangeValue(From: from), note);
            return lineId;
        });

    public long KeepLine(long lineId, DateOnly today, string userId, long seen) => Write((connection, transaction) =>
    {
        CheckSeen(connection, transaction, lineId, seen);
        var line = Line(connection, transaction, lineId);
        if (line.StoppedFrom is not { } stop)
            throw new ArgumentException($"Budget line {lineId} is not stopped.", nameof(lineId));
        var others = ReadLines(connection, transaction).Where(other => other.Id != lineId).ToList();
        var place = LineNames.Place(others, [line with { StoppedFrom = null }], today, since: today, stored: line);
        if (place.Taken is { } taken)
            throw new LineTakenException(taken);

        if ((place.Group, place.Name) != (line.Group, line.Name))
            Rename(connection, transaction, lineId, place.Group, place.Name, line.Part, userId, null);
        Insert(connection, transaction, "UPDATE budget_line SET stopped_from = NULL WHERE id = $id", ("$id", lineId));
        return Record(connection, transaction, userId, ChangeKind.LineKept, lineId, new ChangeValue(From: stop),
            new ChangeValue());
    });

    public void StopAgain(long changeId, string userId)
    {
        var kept = Changes().SingleOrDefault(change => change.Id == changeId);
        if (kept is not { Kind: ChangeKind.LineKept, LineId: { } lineId, Old.From: { } stop })
            throw new ArgumentException($"Change {changeId} did not take back a stop.", nameof(changeId));

        StopLine(lineId, stop, userId, seen: changeId);
    }

    public void Rename(long lineId, string group, string name, string? part, string userId) => Write((connection, transaction) =>
    {
        Rename(connection, transaction, lineId, group, name, part, userId, null);
        return lineId;
    });

    private void MarkThroughJoint(SqliteConnection connection, SqliteTransaction transaction, BudgetLine line, bool through,
        string userId, string? note)
    {
        RequirePersonal(line.Owner, through);
        Insert(connection, transaction, "UPDATE budget_line SET through_joint = $through WHERE id = $id",
            ("$through", through ? 1 : 0), ("$id", line.Id));
        Record(connection, transaction, userId, ChangeKind.LineCorrected, line.Id,
            new ChangeValue(ThroughJoint: !through), new ChangeValue(ThroughJoint: through), note);
    }

    private static void RequirePersonal(string owner, bool through)
    {
        if (through && owner == BudgetView.Joint)
            throw new ArgumentException("Only a personal line can be paid through the joint account.", nameof(through));
    }

    private long ChangeAmount(SqliteConnection connection, SqliteTransaction transaction, long lineId, AmountVersion version,
        string? note, string userId)
    {
        var line = Line(connection, transaction, lineId);
        if (version.From >= line.StoppedFrom)
            throw new InvalidOperationException(
                $"Budget line {lineId} is stopped from {Text(line.StoppedFrom)}. A new amount must start before that date.");

        var old = line.On(version.From ?? DateOnly.MinValue);
        var added = InsertVersion(connection, transaction, lineId, version);
        var change = Record(connection, transaction, userId, ChangeKind.AmountChanged, lineId,
            old is null ? null : Value(old), Value(version), note);
        Insert(connection, transaction, "INSERT INTO amount_change(change_id, version_id) VALUES ($change, $version)",
            ("$change", change), ("$version", added));
        return change;
    }

    private long Rename(SqliteConnection connection, SqliteTransaction transaction, long lineId, string group, string name,
        string? part, string userId, string? note)
    {
        var line = Line(connection, transaction, lineId);
        Insert(connection, transaction, "UPDATE budget_line SET group_name = $group, name = $name, part = $part WHERE id = $id",
            ("$group", group), ("$name", name), ("$part", part), ("$id", lineId));
        return Record(connection, transaction, userId, ChangeKind.LineRenamed, lineId,
            new ChangeValue(Group: line.Group, Name: line.Name, Part: line.Part),
            new ChangeValue(Group: group, Name: name, Part: part), note);
    }

    private static long? Repeated(SqliteConnection connection, SqliteTransaction transaction, NewLine line, string userId,
        long seen)
    {
        var added = new HashSet<long>();
        using (var command = Command(connection, transaction,
            "SELECT line_id FROM budget_change WHERE kind = $kind AND user_id = $user AND id > $seen",
            ("$kind", nameof(ChangeKind.LineAdded)), ("$user", userId), ("$seen", seen)))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                added.Add(reader.GetInt64(0));
        }

        return ReadLines(connection, transaction).FirstOrDefault(other => added.Contains(other.Id)
            && (other.Owner, other.Group, other.Name, other.Part, other.Kind, other.Versions[0], other.ThroughJoint)
                == (line.Owner, line.Group, line.Name, line.Part, line.Kind, line.Amount, line.ThroughJoint))?.Id;
    }

    private static void CheckSeen(SqliteConnection connection, SqliteTransaction transaction, long lineId, long seen) =>
        Check(connection, transaction, seen, "SELECT COALESCE(MAX(id), 0) FROM budget_change WHERE line_id = $value", lineId);

    private static void Check(SqliteConnection connection, SqliteTransaction transaction, long seen, string sql, object value)
    {
        using var command = Command(connection, transaction, sql, ("$value", value));
        if ((long)command.ExecuteScalar()! != seen)
            throw new ChangedMeanwhileException();
    }

    public IReadOnlyList<Income> Incomes()
    {
        using var connection = database.Open();
        return ReadIncomes(connection, null);
    }

    public void AddIncome(Income income, string userId, string? note = null, long? seen = null) => Write((connection, transaction) =>
    {
        if (seen is { } expected)
            Check(connection, transaction, expected, "SELECT COALESCE(MAX(id), 0) FROM budget_change WHERE kind = $value",
                nameof(ChangeKind.IncomeAdded));
        return InsertIncome(connection, transaction, income, userId, note);
    });

    public IReadOnlyList<Change> Changes()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT id, at, user_id, kind, line_id, old_value, new_value, note, " +
            "EXISTS (SELECT 1 FROM amount_change a WHERE a.undone_by IS NOT NULL AND c.id IN (a.change_id, a.undone_by)), " +
            "EXISTS (SELECT 1 FROM amount_change a JOIN calculation k ON k.version_id = a.version_id WHERE a.change_id = c.id) " +
            "FROM budget_change c ORDER BY id");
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
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetInt64(8) != 0,
                reader.GetInt64(9) != 0));
        }

        return changes;
    }

    private long Write(Func<SqliteConnection, SqliteTransaction, long> write)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var result = write(connection, transaction);
        transaction.Commit();
        Written?.Invoke();
        return result;
    }

    private long Record(SqliteConnection connection, SqliteTransaction transaction, string userId, ChangeKind kind,
        long? lineId, ChangeValue? old, ChangeValue? @new, string? note = null) =>
        Insert(connection, transaction,
            "INSERT INTO budget_change(at, user_id, kind, line_id, old_value, new_value, note) " +
            "VALUES ($at, $user, $kind, $line, $old, $new, $note)",
            ("$at", time.GetUtcNow().UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture)),
            ("$user", userId), ("$kind", kind.ToString()), ("$line", lineId),
            ("$old", Serialize(old)), ("$new", Serialize(@new)), ("$note", note));

    private long InsertLine(SqliteConnection connection, SqliteTransaction transaction, NewLine line, string userId,
        string? note = null)
    {
        RequirePersonal(line.Owner, line.ThroughJoint);
        var id = Insert(connection, transaction,
            "INSERT INTO budget_line(owner, group_name, name, part, kind, through_joint) " +
            "VALUES ($owner, $group, $name, $part, $kind, $through)",
            ("$owner", line.Owner), ("$group", line.Group), ("$name", line.Name), ("$part", line.Part),
            ("$kind", line.Kind.ToString()), ("$through", line.ThroughJoint ? 1 : 0));
        InsertVersion(connection, transaction, id, line.Amount);
        Record(connection, transaction, userId, ChangeKind.LineAdded, id, null,
            Value(line.Amount) with
            {
                Owner = line.Owner, Group = line.Group, Name = line.Name, Part = line.Part,
                ThroughJoint = line.ThroughJoint ? true : null,
            }, note);
        return id;
    }

    private long InsertIncome(SqliteConnection connection, SqliteTransaction transaction, Income income, string userId,
        string? note = null)
    {
        var date = income.From ?? DateOnly.MinValue;
        var old = ReadIncomes(connection, transaction)
            .Where(other => other.Owner == income.Owner && (other.From ?? DateOnly.MinValue) <= date)
            .OrderBy(other => other.From ?? DateOnly.MinValue)
            .LastOrDefault();
        var id = Insert(connection, transaction, "INSERT INTO income(owner, cents, from_date) VALUES ($owner, $cents, $from)",
            ("$owner", income.Owner), ("$cents", Cents(income.Amount)), ("$from", Text(income.From)));
        PersonRows.Make(connection, transaction, income.Owner);
        Record(connection, transaction, userId, ChangeKind.IncomeAdded, null,
            old is null ? null : Value(old), Value(income), note);
        return id;
    }

    private static long InsertVersion(SqliteConnection connection, SqliteTransaction transaction, long lineId, AmountVersion version) =>
        Insert(connection, transaction,
            "INSERT INTO amount_version(line_id, cents, months, weeks, from_date) VALUES ($line, $cents, $months, $weeks, $from)",
            ("$line", lineId), ("$cents", Cents(version.Amount)), ("$months", version.Rhythm.Months),
            ("$weeks", version.Rhythm.Weeks), ("$from", Text(version.From)));

    private static BudgetLine Line(SqliteConnection connection, SqliteTransaction transaction, long lineId) =>
        ReadLines(connection, transaction).SingleOrDefault(line => line.Id == lineId)
        ?? throw new ArgumentException($"There is no budget line {lineId}.", nameof(lineId));

    internal static List<BudgetLine> ReadLines(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT l.id, l.owner, l.group_name, l.name, l.part, l.kind, l.stopped_from, v.cents, v.months, v.weeks, v.from_date, l.through_joint " +
            "FROM budget_line l JOIN amount_version v ON v.line_id = l.id " +
            "WHERE " + NotUndone + " ORDER BY l.id, v.id");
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
                    versions, Date(reader, 6), reader.GetInt64(11) != 0));
            }

            versions.Add(new AmountVersion(Euros(reader.GetInt64(7)), ToRhythm(reader.GetInt32(8), reader.GetInt32(9)), Date(reader, 10)));
        }

        return lines;
    }

    internal static List<Income> ReadIncomes(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction, "SELECT owner, cents, from_date FROM income ORDER BY id");
        using var reader = command.ExecuteReader();
        var incomes = new List<Income>();
        while (reader.Read())
            incomes.Add(new Income(reader.GetString(0), Euros(reader.GetInt64(1)), Date(reader, 2)));

        return incomes;
    }

    private static Rhythm ToRhythm(int months, int weeks) =>
        months > 0 ? Rhythm.EveryMonths(months) : Rhythm.EveryWeeks(weeks);

    private static ChangeValue Value(AmountVersion version) =>
        new(Amount: version.Amount, Rhythm: version.Rhythm, From: version.From);

    private static ChangeValue Value(Income income) =>
        new(Owner: income.Owner, Amount: income.Amount, From: income.From);

    private static string? Serialize(ChangeValue? value) =>
        value is null
            ? null
            : JsonSerializer.Serialize(new StoredValue(value.Owner, value.Group, value.Name, value.Part,
                value.Amount is { } amount ? Cents(amount) : null, value.Rhythm?.Months, value.Rhythm?.Weeks, value.From,
                value.Kind?.ToString(), value.ThroughJoint, value.Day), Json);

    private static ChangeValue Parse(string json)
    {
        var stored = JsonSerializer.Deserialize<StoredValue>(json, Json)!;
        return new ChangeValue(stored.Owner, stored.Group, stored.Name, stored.Part,
            stored.Cents is { } cents ? Euros(cents) : null,
            stored.Months is { } months && stored.Weeks is { } weeks ? ToRhythm(months, weeks) : null,
            stored.From,
            stored.Kind is { } kind ? Enum.Parse<LineKind>(kind) : null,
            stored.ThroughJoint,
            stored.Day);
    }

    private sealed record StoredCalculation(IReadOnlyList<CalcRow> Rows, IReadOnlyDictionary<string, decimal> Shared);

    private sealed record StoredValue(
        string? Owner, string? Group, string? Name, string? Part, long? Cents, int? Months, int? Weeks, DateOnly? From, string? Kind,
        bool? ThroughJoint, int? Day = null);
}
