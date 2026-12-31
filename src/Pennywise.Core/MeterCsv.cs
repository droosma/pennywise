using System.Globalization;

namespace Pennywise.Core;

public sealed record MeterRow(int Line, DateOnly Date, string Meter, decimal Value);

public sealed record MeterFile(IReadOnlyList<MeterRow> Rows, IReadOnlyList<RowError> Errors);

public static class MeterCsv
{
    private const string Header = "date;meter;reading";
    private static readonly string[] Dates = ["yyyy-MM-dd", "dd-MM-yyyy", "d-M-yyyy"];

    public static MeterFile Read(string text, Func<string, decimal?> number, DateOnly today)
    {
        var lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        if (!lines[0].Trim().Equals(Header, StringComparison.OrdinalIgnoreCase))
            return new MeterFile([], [new RowError(1, $"Line 1: the first line must be “{Header}”.")]);

        var rows = new List<MeterRow>();
        var errors = new List<RowError>();
        for (var index = 1; index < lines.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
                continue;

            var line = index + 1;
            var fields = lines[index].Split(';').Select(field => field.Trim()).ToArray();
            string? problem = null;
            if (fields.Length != 3)
                problem = $"{fields.Length} fields instead of 3.";
            else if (!DateOnly.TryParseExact(fields[0], Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                problem = $"'{fields[0]}' is not a date.";
            else if (date > today)
                problem = $"'{fields[0]}' is after today.";
            else if (number(fields[2]) is not { } value || value < 0)
                problem = $"'{fields[2]}' is not a reading.";
            else
                rows.Add(new MeterRow(line, date, fields[1], value));

            if (problem is not null)
                errors.Add(new RowError(line, $"Line {line}: {problem}"));
        }

        return new MeterFile(rows, errors);
    }
}
