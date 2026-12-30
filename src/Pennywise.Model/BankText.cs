using System.Text.RegularExpressions;

namespace Pennywise.Model;

internal static partial class BankText
{
    private const int Longest = 300;

    public static string Clean(string text)
    {
        var clean = Iban().Replace(text, "#");
        clean = Word().Replace(clean, word => Hidden(word.Value) ? "#" : word.Value);
        return clean.Length > Longest ? clean[..Longest] : clean;
    }

    [GeneratedRegex(@"(?<![A-Z0-9])[A-Z]{2}\d{2}(?:[A-Z0-9]{11,30}|(?: ?[A-Z]{4})?(?: ?\d){7,26})(?![A-Z0-9])",
        RegexOptions.IgnoreCase)]
    private static partial Regex Iban();

    private static bool Hidden(string word) => word.Count(char.IsDigit) >= 4 && !YearOrDate().IsMatch(word);

    [GeneratedRegex(@"(?<!\S)(?:\d+\s+)*\d+(?=\p{P}*(?!\S))|\S+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^\p{P}*(?:199\d|20\d\d|\d{2}-\d{2}-\d{4}|\d{4}-\d{2}-\d{2})\p{P}*$")]
    private static partial Regex YearOrDate();
}
