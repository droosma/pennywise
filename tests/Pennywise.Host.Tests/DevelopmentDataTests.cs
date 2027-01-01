using Microsoft.Data.Sqlite;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

[CollectionDefinition(nameof(DevelopmentDataTests), DisableParallelization = true)]
public sealed class MovedDefaultFolder;

[Collection(nameof(DevelopmentDataTests))]
public sealed class DevelopmentDataTests : IDisposable
{
    private const string Variable = "XDG_DATA_HOME";

    private readonly string _home = TemporaryFolders.Create("test");
    private readonly string? _before = Environment.GetEnvironmentVariable(Variable);

    public DevelopmentDataTests()
    {
        Environment.SetEnvironmentVariable(Variable, _home);
        Assert.StartsWith(_home, DataFolder.Default);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Variable, _before);
        SqliteConnection.ClearAllPools();
        Directory.Delete(_home, recursive: true);
    }

    [Fact]
    public void Two_starts_without_a_setting_use_two_temporary_folders_and_not_the_default_folder()
    {
        var first = StartWithoutSetting();
        var second = StartWithoutSetting();

        Assert.NotEqual(first, second);
        Assert.False(Directory.Exists(first));
        Assert.False(Directory.Exists(second));
        Assert.False(Directory.Exists(DataFolder.Default));
    }

    [Fact]
    public void A_folder_from_a_setting_stays_when_the_app_stops()
    {
        var chosen = Path.Combine(_home, "chosen");
        using (var host = new TemporaryHost())
        {
            host.Settings["Data:Folder"] = chosen;
            using var browser = host.CreateBrowser();
        }

        Assert.True(File.Exists(Path.Combine(chosen, "pennywise.db")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/../pennywise")]
    public void The_host_does_not_start_on_the_default_folder_and_does_not_touch_it(string suffix)
    {
        using var host = new TemporaryHost();
        host.Settings["Data:Folder"] = DataFolder.Default + suffix;

        var error = Assert.Throws<InvalidOperationException>(() => host.CreateBrowser());

        Assert.Contains("Choose another folder", error.Message);
        Assert.False(Directory.Exists(DataFolder.Default));
    }

    [Fact]
    public void A_link_to_the_default_folder_is_refused_too()
    {
        var link = Path.Combine(_home, "link");
        Directory.CreateSymbolicLink(link, DataFolder.Default);

        Assert.Throws<InvalidOperationException>(() => DataFolder.Resolve(link, development: true));
    }

    [Fact]
    public void The_host_does_not_start_on_a_copy_of_a_release_database_and_leaves_it_as_it_was()
    {
        using var host = new TemporaryHost();
        var database = new Database(host.Folder);
        Migrator.Run(database, development: false);
        SqliteConnection.ClearAllPools();
        var before = File.ReadAllBytes(database.Path);

        var error = Assert.Throws<InvalidOperationException>(() => host.CreateBrowser());

        Assert.Contains("release build", error.Message);
        Assert.Equal(before, File.ReadAllBytes(database.Path));
        Assert.Equal([database.Path], Directory.GetFileSystemEntries(host.Folder).Where(entry => !entry.EndsWith("-wal") && !entry.EndsWith("-shm")));
    }

    private static string StartWithoutSetting()
    {
        using var host = new TemporaryHost();
        host.Settings["Data:Folder"] = "";
        using var browser = host.CreateBrowser();

        const string Line = "the new temporary folder ";
        var message = Assert.Single(host.Log, entry => entry.Message.Contains(Line)).Message;
        var folder = message[(message.IndexOf(Line, StringComparison.Ordinal) + Line.Length)..];
        Assert.StartsWith("pennywise-dev-", Path.GetFileName(folder));
        Assert.True(File.Exists(Path.Combine(folder, "pennywise.db")));
        return folder;
    }
}
