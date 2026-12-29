using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Pennywise.Data;

internal static class Sql
{
    private const string DateFormat = "yyyy-MM-dd";

    public static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        return command;
    }

    public static long Insert(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql + "; SELECT last_insert_rowid();", parameters);
        return (long)command.ExecuteScalar()!;
    }

    public static long Cents(decimal amount)
    {
        var cents = amount * 100;
        if (cents != decimal.Truncate(cents))
            throw new ArgumentException(
                $"€ {amount.ToString(CultureInfo.InvariantCulture)} is not a whole number of cents.", nameof(amount));

        return (long)cents;
    }

    public static decimal Euros(long cents) => cents / 100m;

    public static string? Text(DateOnly? date) => date?.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static DateOnly? Date(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column)
            ? null
            : DateOnly.ParseExact(reader.GetString(column), DateFormat, CultureInfo.InvariantCulture);
}
