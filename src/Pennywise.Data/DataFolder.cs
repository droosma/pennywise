namespace Pennywise.Data;

public static class DataFolder
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode Others =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static string Default => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "pennywise");

    public static string Resolve(string? setting, bool development)
    {
        if (string.IsNullOrWhiteSpace(setting))
            return development ? Directory.CreateTempSubdirectory("pennywise-dev-").FullName : Default;

        if (development && IsSameFolder(setting, Default))
            throw new InvalidOperationException(
                $"Data:Folder is {Default}, the folder with your real data. A Development build does not open it. " +
                "Choose another folder, or remove the setting to get a temporary one. Pennywise does not start.");

        return setting;
    }

    public static string Ensure(string folder, string? subfolder = null)
    {
        var path = Path.GetFullPath(folder);
        MakeOwnerOnly(path);
        if (subfolder is null)
            return path;

        var inner = Path.Combine(path, subfolder);
        MakeOwnerOnly(inner);
        return inner;
    }

    public static bool IsOpenToOthers(string folder) =>
        !OperatingSystem.IsWindows() && (File.GetUnixFileMode(folder) & Others) != 0;

    private static bool IsSameFolder(string first, string second) => string.Equals(
        Real(first),
        Real(second),
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Real(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Path.GetDirectoryName(path) is not { } parent)
            return path;

        var here = new DirectoryInfo(Path.Combine(Real(parent), Path.GetFileName(path)));
        return here.LinkTarget is null ? here.FullName : Real(here.ResolveLinkTarget(returnFinalTarget: true)!.FullName);
    }

    private static void MakeOwnerOnly(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }

        Directory.CreateDirectory(folder, OwnerOnly);
        if (!IsOpenToOthers(folder))
            return;

        try
        {
            File.SetUnixFileMode(folder, OwnerOnly);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
        }
    }
}
