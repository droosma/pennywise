using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Model;

internal static partial class BankText
{
    private const int Longest = 300;
    private const string YearGroup = @"(?:199\d|20\d\d)(?!\d)";
    private const string OtherGroup = "(?!" + YearGroup + @")\d+";

    private static readonly string[] Dates = ["d-M-yyyy", "d/M/yyyy", "d.M.yyyy", "yyyy-M-d"];

    public static string Clean(string text)
    {
        var clean = Iban().Replace(text, "#");
        clean = Word().Replace(clean, word =>
            Hidden(word.Groups["number"] is { Success: true } run ? run.Value : word.Value)
                ? word.Groups["before"].Value + "#"
                : word.Value);
        return clean.Length > Longest ? clean[..Longest] : clean;
    }

    [GeneratedRegex(@"(?<![A-Z0-9])[A-Z]{2}\d{2}(?:[A-Z0-9]{11,30}|(?: ?[A-Z]{4})?(?: ?\d){7,26})(?![A-Z0-9])",
        RegexOptions.IgnoreCase)]
    private static partial Regex Iban();

    private static bool Hidden(string word) => word.Count(char.IsDigit) >= 4 && !YearOrDate(word);

    private static bool YearOrDate(string word)
    {
        var bare = Punctuation().Replace(word, "");
        return Year().IsMatch(bare)
            || DateOnly.TryParseExact(bare, Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year is >= 1990 and <= 2099;
    }

    [GeneratedRegex(@"(?<!\S)(?<before>[^\d\s]*)(?<number>" + OtherGroup + @"(?:(?:\s+" + YearGroup + @")*\s+" + OtherGroup
        + @")+)(?![\p{L}\p{Nd}]|\p{P}\p{Nd})|\S+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^\p{P}+|\p{P}+$")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"^(?:199\d|20\d\d)$")]
    private static partial Regex Year();
}
