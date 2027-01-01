using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data;

internal static class PersonRows
{
    public static void Make(SqliteConnection connection, SqliteTransaction transaction, string name)
    {
        if (name == BudgetView.Joint)
            return;

        using var command = Sql.Command(connection, transaction,
            "INSERT INTO person(name) VALUES ($name) ON CONFLICT(name) DO NOTHING", ("$name", name));
        command.ExecuteNonQuery();
    }
}
