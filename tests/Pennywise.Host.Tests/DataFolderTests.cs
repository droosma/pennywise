using Microsoft.Data.Sqlite;

namespace Pennywise.Host.Tests;

public sealed class DataFolderTests : IDisposable
{
    private readonly TemporaryHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Starting_makes_the_database_in_the_data_folder()
    {
        _host.CreateClient();

        Assert.True(File.Exists(Path.Combine(_host.Folder, "pennywise.db")));
    }

    [Fact]
    public void A_database_from_a_newer_version_stops_the_start_with_the_reason()
    {
        using (var newer = new SqliteConnection($"Data Source={Path.Combine(_host.Folder, "pennywise.db")};Pooling=False"))
        {
            newer.Open();
            using var command = newer.CreateCommand();
            command.CommandText =
                "CREATE TABLE migration(number INTEGER PRIMARY KEY, name TEXT, applied_at TEXT); " +
                "INSERT INTO migration VALUES (9999, '9999_later', '2027-01-01T00:00:00Z');";
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<InvalidOperationException>(() => _host.CreateClient());

        Assert.Contains("Start a newer version of Pennywise", error.Message);
    }
}
