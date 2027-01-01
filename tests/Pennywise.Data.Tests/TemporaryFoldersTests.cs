namespace Pennywise.Data.Tests;

public sealed class TemporaryFoldersTests : IDisposable
{
    private const int Gone = 2_000_000_000;

    private readonly string _temporary = TemporaryFolders.Create("test");

    public void Dispose() => Directory.Delete(_temporary, recursive: true);

    [Fact]
    public void A_folder_that_Pennywise_makes_is_below_a_folder_with_its_user_and_process()
    {
        var run = Path.GetFileName(Path.GetDirectoryName(_temporary));

        Assert.StartsWith($"pennywise-run-{TemporaryFolders.User}-{Environment.ProcessId}-", run);
    }

    [Fact]
    public void The_folder_of_a_run_whose_process_is_gone_is_removed_with_all_in_it()
    {
        var left = Make(Name(Gone));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(left, "data")).FullName, "pennywise.db"), "x");

        TemporaryFolders.RemoveLeftOvers(_temporary);

        Assert.Equal(OperatingSystem.IsLinux(), !Directory.Exists(left));
    }

    [Fact]
    public void The_folder_of_a_run_that_still_runs_stays()
    {
        var running = Make(Name(Environment.ProcessId));

        TemporaryFolders.RemoveLeftOvers(_temporary);

        Assert.True(Directory.Exists(running));
    }

    [Fact]
    public void A_folder_with_a_similar_name_or_of_another_user_stays()
    {
        var user = TemporaryFolders.User;
        string[] similar =
        [
            Make("pennywise-dev-abc123"),
            Make($"pennywise-run-{user}-{Gone}"),
            Make($"pennywise-run-{user}-{Gone}-abc123-copy"),
            Make($"pennywise-run-{user}-abc-abc123"),
            Make($"my-pennywise-run-{user}-{Gone}-abc123"),
            Make($"pennywise-run-{user + 1}-{Gone}-abc123"),
        ];

        TemporaryFolders.RemoveLeftOvers(_temporary);

        Assert.All(similar, folder => Assert.True(Directory.Exists(folder), folder));
    }

    [Theory]
    [InlineData("")]
    [InlineData("data")]
    public void A_folder_that_a_setting_named_stays_in_each_later_sweep(string below)
    {
        var chosen = Make(Name(Gone));
        TemporaryFolders.Keep(Path.Combine(chosen, below), null, "");

        TemporaryFolders.RemoveLeftOvers(_temporary);
        TemporaryFolders.Remove(chosen);

        Assert.True(Directory.Exists(chosen));
    }

    [Fact]
    public void A_folder_that_a_setting_named_through_a_link_stays()
    {
        var chosen = Make(Name(Gone));
        var link = Path.Combine(_temporary, "link");
        Directory.CreateSymbolicLink(link, chosen);
        TemporaryFolders.Keep(link);

        TemporaryFolders.RemoveLeftOvers(_temporary);

        Assert.True(Directory.Exists(chosen));
    }

    [Fact]
    public void A_setting_in_the_folder_of_the_own_run_does_not_keep_that_folder()
    {
        var run = Path.GetDirectoryName(_temporary)!;

        TemporaryFolders.Keep(_temporary);

        Assert.False(File.Exists(Path.Combine(run, "chosen-by-a-setting")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_folder_in_which_a_process_has_a_file_open_stays(bool temporaryIsALink)
    {
        if (!OperatingSystem.IsLinux())
            return;

        var used = Make(Name(Gone));
        using var open = File.Create(Path.Combine(used, "pennywise.db"));

        var temporary = _temporary;
        if (temporaryIsALink)
            temporary = Directory.CreateSymbolicLink(Path.Combine(Make("other"), "temporary"), _temporary).FullName;

        TemporaryFolders.RemoveLeftOvers(temporary);

        Assert.True(File.Exists(open.Name));
    }

    [Fact]
    public void A_link_with_the_name_of_a_run_and_its_target_stay()
    {
        var target = Make("chosen");
        var link = Path.Combine(_temporary, Name(Gone));
        Directory.CreateSymbolicLink(link, target);

        TemporaryFolders.RemoveLeftOvers(_temporary);

        Assert.True(Directory.Exists(link));
        Assert.True(Directory.Exists(target));
    }

    private static string Name(int process) => $"pennywise-run-{TemporaryFolders.User}-{process}-abc123";

    private string Make(string name) => Directory.CreateDirectory(Path.Combine(_temporary, name)).FullName;
}
