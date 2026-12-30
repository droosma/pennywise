using System.Text.RegularExpressions;

namespace Pennywise.Model;

internal static partial class BankText
{
    private const int Longest = 300;

    public static string Clean(string text)
    {
        var clean = Iban().Replace(text, "#");
        clean = Labelled().Replace(clean, "${label}#");
        clean = Word().Replace(clean, word => word.Value.Count(char.IsDigit) >= 6 ? Number().Replace(word.Value, "#") : word.Value);
        clean = SpacedNumber().Replace(clean, number => number.Value.Count(char.IsDigit) >= 6 ? "#" : number.Value);
        return clean.Length > Longest ? clean[..Longest] : clean;
    }

    [GeneratedRegex(@"(?<![A-Z0-9])[A-Z]{2}\d{2}(?:[A-Z0-9]{11,30}|(?: ?[A-Z]{4})?(?: ?\d){7,26})(?![A-Z0-9])",
        RegexOptions.IgnoreCase)]
    private static partial Regex Iban();

    [GeneratedRegex(
        @"(?<label>(?:machtiging|mandaat|mandate|kenmerk|referentie|reference|\bref\b|\beref\b|\bmarf\b|nummer|nr(?![a-z])|\bid\b)[a-z]*[\s.:=#-]*)(?:\p{L}+[\s.,:/_()-]+){0,3}\S*\d\S*(?:[\s./_-]+\S*\d\S*)*",
        RegexOptions.IgnoreCase)]
    private static partial Regex Labelled();

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\S*\d\S*")]
    private static partial Regex Number();

    [GeneratedRegex(@"\d(?:[ ./_-]?\d)*")]
    private static partial Regex SpacedNumber();
}
