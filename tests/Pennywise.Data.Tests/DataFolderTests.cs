namespace Pennywise.Data.Tests;

public sealed class DataFolderTests : IDisposable
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Opening_the_database_first_makes_the_data_folder_for_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
            return;

        var folder = Path.Combine(_root, "data");

        new Database(folder).Open().Dispose();

        Assert.Equal(OwnerOnly, File.GetUnixFileMode(folder));
    }

    [Fact]
    public void Making_a_subfolder_first_makes_both_for_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
            return;

        var folder = Path.Combine(_root, "data");

        var keys = DataFolder.Ensure(folder, "keys");

        Assert.Equal(Path.Combine(folder, "keys"), keys);
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(folder));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(keys));
    }

    [Fact]
    public void A_folder_whose_rights_cannot_be_changed_is_reported_as_open()
    {
        if (!OperatingSystem.IsLinux())
            return;

        const string unchangeable = "/proc/self/attr";

        DataFolder.Ensure(unchangeable);

        Assert.True(DataFolder.IsOpenToOthers(unchangeable));
    }
}
