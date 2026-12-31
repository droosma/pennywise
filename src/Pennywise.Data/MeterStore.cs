using System.Globalization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed class MeterStore(Database database)
{
    public long Add(string name, string unit)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var id = Insert(connection, transaction, "INSERT INTO meter(name, unit) VALUES ($name, $unit)",
            ("$name", name), ("$unit", unit));
        transaction.Commit();
        return id;
    }

    public IReadOnlyList<Meter> All()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT id, name, unit FROM meter ORDER BY name");
        using var reader = command.ExecuteReader();
        var meters = new List<Meter>();
        while (reader.Read())
            meters.Add(new Meter(reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));

        return meters;
    }

    public ILookup<long, Reading> Readings() =>
        Entered().Select(entered => entered.Reading).ToLookup(reading => reading.MeterId);

    public IReadOnlyList<EnteredReading> Entered() => Kept("NOT IN");

    public IReadOnlyList<EnteredReading> Removed() => Kept("IN");

    public void AddReadings(IEnumerable<Reading> readings, string userId)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var reading in readings)
        {
            Execute(connection, transaction,
                "INSERT INTO reading(meter_id, date, value, new_meter, user_id, entered_at) " +
                "VALUES ($meter, $date, $value, $new, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
                ("$meter", reading.MeterId), ("$date", Text(reading.Date)),
                ("$value", reading.Value.ToString(CultureInfo.InvariantCulture)), ("$new", reading.NewMeter ? 1 : 0),
                ("$user", userId));
        }

        transaction.Commit();
    }

    public void Remove(long id, string userId)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction,
            "INSERT OR IGNORE INTO reading_removed(reading_id, user_id, removed_at) " +
            "SELECT id, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now') FROM reading WHERE id = $id",
            ("$id", id), ("$user", userId));
        transaction.Commit();
    }

    public void PutBack(long id)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM reading_removed WHERE reading_id = $id", ("$id", id));
        transaction.Commit();
    }

    public IReadOnlyList<MeterLink> Links()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT line_id, block, row_name, meter_id, minus_id FROM meter_link");
        using var reader = command.ExecuteReader();
        var links = new List<MeterLink>();
        while (reader.Read())
        {
            links.Add(new MeterLink(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4)));
        }

        return links;
    }

    public void Connect(long lineId, string block, string row, long? meterId, long? minusId)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction,
            meterId is null
                ? "DELETE FROM meter_link WHERE line_id = $line AND block = $block AND row_name = $row"
                : "INSERT INTO meter_link(line_id, block, row_name, meter_id, minus_id) " +
                  "VALUES ($line, $block, $row, $meter, $minus) " +
                  "ON CONFLICT(line_id, block, row_name) DO UPDATE SET meter_id = $meter, minus_id = $minus",
            ("$line", lineId), ("$block", block), ("$row", row), ("$meter", meterId), ("$minus", minusId));
        transaction.Commit();
    }

    private List<EnteredReading> Kept(string removed)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT id, meter_id, date, value, new_meter FROM reading " +
            $"WHERE id {removed} (SELECT reading_id FROM reading_removed) ORDER BY id");
        using var reader = command.ExecuteReader();
        var readings = new List<EnteredReading>();
        while (reader.Read())
        {
            readings.Add(new EnteredReading(reader.GetInt64(0), new Reading(reader.GetInt64(1), Date(reader, 2)!.Value,
                decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture), reader.GetInt64(4) != 0)));
        }

        return readings;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }
}
