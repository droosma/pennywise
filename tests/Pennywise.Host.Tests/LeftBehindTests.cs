using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed class LeftBehindTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _temporary = TemporaryFolders.Create("t");
    private readonly List<Process> _started = [];

    public void Dispose()
    {
        foreach (var process in _started)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
        }

        Directory.Delete(_temporary, recursive: true);
    }

    [Fact]
    public async Task A_Development_app_without_a_data_folder_leaves_none_when_it_stops()
    {
        var app = await StartApp();
        Assert.Single(Directory.GetDirectories(_temporary));

        await Stop(app);

        Assert.Empty(Directory.GetDirectories(_temporary));
    }

    [Fact]
    public async Task The_folder_of_an_app_that_is_killed_is_removed_by_the_next_start()
    {
        var killed = await StartApp();
        var left = Assert.Single(Directory.GetDirectories(_temporary));
        killed.Kill();
        await killed.WaitForExitAsync();
        Assert.True(Directory.Exists(left));

        var next = await StartApp();

        Assert.Equal(OperatingSystem.IsLinux(), !Directory.Exists(left));
        await Stop(next);
        if (OperatingSystem.IsLinux())
            Assert.Empty(Directory.GetDirectories(_temporary));
    }

    [Fact]
    public async Task A_folder_that_the_user_chose_in_a_killed_run_stays_after_later_starts()
    {
        var killed = await StartApp();
        var left = Assert.Single(Directory.GetDirectories(_temporary));
        var chosen = Assert.Single(Directory.GetDirectories(left));
        killed.Kill();
        await killed.WaitForExitAsync();

        await Stop(await StartApp(chosen));
        await Stop(await StartApp());

        Assert.True(File.Exists(Path.Combine(chosen, "pennywise.db")));
    }

    [Fact]
    public async Task The_browser_ends_when_the_process_that_started_it_is_killed()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var data = Path.Combine(_temporary, "data");
        Household.Fill(data, new DateOnly(2027, 1, 10), "Development");
        var demo = Start(Path.GetDirectoryName(_temporary)!, "Pennywise.Demo.dll", "shoot", data,
            $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}", Path.Combine(_temporary, "look"));
        using var timeout = new CancellationTokenSource(Patience);
        using var asked = await silent.AcceptTcpClientAsync(timeout.Token);
        var browser = Descendants(demo.Id);
        Assert.Contains(browser, process => CommandLine(process).Contains("--user-data-dir="));

        demo.Kill();

        await Until(() => browser.All(process => CommandLine(process).Length == 0), "the browser still runs");
    }

    private static List<int> Descendants(int process)
    {
        var parents = Directory.GetDirectories("/proc")
            .Select(folder => int.TryParse(Path.GetFileName(folder), out var id) ? id : 0)
            .Where(id => id > 0)
            .ToLookup(Parent);
        var found = parents[process].ToList();
        for (var next = 0; next < found.Count; next++)
            found.AddRange(parents[found[next]]);
        return found;
    }

    private static int Parent(int process)
    {
        var stat = Read($"/proc/{process}/stat");
        return stat.Length == 0 ? 0 : int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[1]);
    }

    private static string CommandLine(int process) => Read($"/proc/{process}/cmdline");

    private static string Read(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static async Task Until(Func<bool> there, string otherwise)
    {
        var watch = Stopwatch.StartNew();
        while (!there())
        {
            Assert.True(watch.Elapsed < Patience, otherwise);
            await Task.Delay(100);
        }
    }

    private async Task<Process> StartApp(string data = "")
    {
        var app = Start(_temporary, "Pennywise.Host.dll", "--urls", "http://127.0.0.1:0", $"--Data:Folder={data}");
        var output = new List<string>();
        using var timeout = new CancellationTokenSource(Patience);
        while (await app.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
        {
            output.Add(line);
            if (line.Contains("Application started"))
            {
                _ = app.StandardOutput.ReadToEndAsync();
                return app;
            }
        }

        Assert.Fail($"Pennywise did not start:\n{string.Join('\n', output)}");
        return app;
    }

    private static async Task Stop(Process app)
    {
        app.StandardInput.Close();
        using var timeout = new CancellationTokenSource(Patience);
        await app.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, app.ExitCode);
    }

    private Process Start(string temporary, string program, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory, RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        foreach (var argument in arguments.Prepend(Path.Combine(AppContext.BaseDirectory, program)))
            start.ArgumentList.Add(argument);
        start.Environment["TMPDIR"] = temporary;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["Excel__Folder"] = "";
        start.Environment["Testing__StopWhenInputCloses"] = "true";

        var process = Process.Start(start)!;
        _started.Add(process);
        return process;
    }
}
