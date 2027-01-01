using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Pennywise.Data;

public static partial class TemporaryFolders
{
    private const string Kind = "pennywise-run-";
    private const string Chosen = "chosen-by-a-setting";

    private static readonly Lazy<string> Run = new(Open);
    private static int _swept;

    public static uint User { get; } = OperatingSystem.IsWindows() ? 0 : getuid();

    public static string Create(string name) =>
        DataFolder.Ensure(Path.Combine(Run.Value, $"{name}-{Path.GetRandomFileName()[..6]}"));

    public static void Keep(params string?[] settings)
    {
        var own = RunAbove(Run.IsValueCreated ? Run.Value : Path.GetTempPath());
        foreach (var setting in settings)
        {
            if (!string.IsNullOrWhiteSpace(setting) && RunAbove(setting) is { } run && run != own)
                File.WriteAllText(Path.Combine(DataFolder.Ensure(run), Chosen), "");
        }
    }

    public static void RemoveLeftOversOnce()
    {
        if (Interlocked.Exchange(ref _swept, 1) == 0)
            RemoveLeftOvers(Path.GetTempPath());
    }

    public static void RemoveLeftOvers(string temporary)
    {
        foreach (var folder in Directory.GetDirectories(DataFolder.Real(temporary), Kind + "*"))
        {
            if (Owner(folder) is { } process
                && new DirectoryInfo(folder).LinkTarget is null
                && !IsRunning(process)
                && !MayBeInUse(folder))
                Remove(folder);
        }
    }

    public static void Remove(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !IsChosen(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Open()
    {
        var temporary = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        if (Owner(temporary) is not null)
            return temporary;

        RemoveLeftOversOnce();
        var run = Directory.CreateTempSubdirectory($"{Kind}{User}-{Environment.ProcessId}-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Remove(run);
        return run;
    }

    private static int? Owner(string folder)
    {
        var name = RunName().Match(Path.GetFileName(folder));
        return name.Success && name.Groups["user"].Value == User.ToString() && int.TryParse(name.Groups["process"].Value, out var process)
            ? process
            : null;
    }

    private static string? RunAbove(string folder)
    {
        for (var next = DataFolder.Real(folder); next is not null; next = Path.GetDirectoryName(next))
        {
            if (Owner(next) is not null)
                return next;
        }

        return null;
    }

    private static bool IsChosen(string folder) =>
        RunAbove(folder) is { } run && File.Exists(Path.Combine(run, Chosen));

    private static bool IsRunning(int process)
    {
        try
        {
            using var found = Process.GetProcessById(process);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsWithin(string path, string folder) =>
        path == folder || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static bool MayBeInUse(string folder) =>
        !OperatingSystem.IsLinux() || Directory.GetDirectories("/proc")
            .Where(process => int.TryParse(Path.GetFileName(process), out _))
            .Any(process => Holds(process, folder));

    private static bool Holds(string process, string folder)
    {
        try
        {
            return Directory.GetFileSystemEntries(Path.Combine(process, "fd"))
                .Append(Path.Combine(process, "cwd"))
                .Any(link => new FileInfo(link).LinkTarget is { } target && IsWithin(target, folder));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("libc")]
    private static extern uint getuid();

    [GeneratedRegex(@"^pennywise-run-(?<user>\d+)-(?<process>\d+)-([A-Za-z0-9]{6}|[a-z0-9]{8}\.[a-z0-9]{3})$")]
    private static partial Regex RunName();
}
