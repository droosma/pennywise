using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Data;

public sealed partial class Copies(Database database, string folder)
{
    public const string Daily = "daily";

    private const int DailyKept = 14;
    private const int MigrationKept = 5;

    public string Folder { get; } = Path.GetFullPath(folder);

    public static Copies Beside(Database database) =>
        new(database, Path.Combine(Path.GetDirectoryName(database.Path)!, "copies"));

    public bool Has(string reason, DateTimeOffset now) => File.Exists(FileFor(reason, now));

    public string Make(string reason, DateTimeOffset now)
    {
        DataFolder.Ensure(Folder);
        var copy = FileFor(reason, now);
        var unfinished = copy + ".tmp";
        File.Delete(unfinished);
        try
        {
            using (var connection = database.Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "VACUUM INTO $file";
                command.Parameters.AddWithValue("$file", unfinished);
                command.ExecuteNonQuery();
            }

            File.Move(unfinished, copy, overwrite: true);
            return copy;
        }
        finally
        {
            File.Delete(unfinished);
        }
    }

    public void Prune()
    {
        if (!Directory.Exists(Folder))
            return;

        var copies = Directory.GetFiles(Folder)
            .Select(file => (File: file, Name: CopyName().Match(Path.GetFileName(file))))
            .Where(copy => copy.Name.Success)
            .OrderByDescending(copy => copy.Name.Value, StringComparer.Ordinal)
            .ToLookup(copy => copy.Name.Groups["reason"].Value == Daily, copy => copy.File);

        foreach (var file in copies[true].Skip(DailyKept).Concat(copies[false].Skip(MigrationKept)))
            File.Delete(file);
    }

    private string FileFor(string reason, DateTimeOffset now) =>
        Path.Combine(Folder, string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd}-{reason}.db"));

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}-(?<reason>daily|before-\d{4})\.db$")]
    private static partial Regex CopyName();
}
