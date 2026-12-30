using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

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
    public void Starting_without_a_data_folder_makes_it_and_the_keys_for_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
            return;

        var folder = Path.Combine(_host.Folder, "data");
        _host.Settings["Data:Folder"] = folder;

        _host.CreateClient();

        Assert.Equal(OwnerOnly, File.GetUnixFileMode(folder));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(Path.Combine(folder, "keys")));
    }

    [Fact]
    public void Starting_closes_an_open_data_folder_and_keeps_its_files()
    {
        if (OperatingSystem.IsWindows())
            return;

        var keys = Directory.CreateDirectory(Path.Combine(_host.Folder, "keys")).FullName;
        var file = Path.Combine(_host.Folder, "note.txt");
        File.WriteAllText(file, "made up");
        File.SetUnixFileMode(_host.Folder, OpenToGroup);
        File.SetUnixFileMode(keys, OpenToGroup);

        _host.CreateClient();

        Assert.Equal(OwnerOnly, File.GetUnixFileMode(_host.Folder));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(keys));
        Assert.Equal("made up", File.ReadAllText(file));
    }

    [Fact]
    public void A_data_folder_that_stays_open_gives_a_warning_that_says_what_to_do()
    {
        if (OperatingSystem.IsWindows())
            return;

        File.SetUnixFileMode(_host.Folder, OpenToGroup);
        var logger = new Warnings();

        logger.WarnWhenOpenToOthers(_host.Folder);

        var warning = Assert.Single(logger.Messages);
        Assert.Contains(_host.Folder, warning);
        Assert.Contains("chmod 700", warning);
    }

    [Fact]
    public void A_data_folder_for_the_owner_only_gives_no_warning()
    {
        var logger = new Warnings();

        logger.WarnWhenOpenToOthers(_host.Folder);

        Assert.Empty(logger.Messages);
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

        _host.Environment = "Production";
        var error = Assert.Throws<InvalidOperationException>(() => _host.CreateClient());

        Assert.Contains("Start a newer version of Pennywise", error.Message);
    }

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode OpenToGroup =
        OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private sealed class Warnings : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Messages.Add(formatter(state, exception));
        }
    }
}
