using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public static partial class ShopName
{
    private static readonly HashSet<string> Ordinary =
    [
        "apotheek", "bakery", "bakker", "bakkerij", "bar", "brasserie", "butcher", "bv", "cafe", "cafetaria", "center",
        "centre", "centrum", "city", "de", "den", "der", "drogist", "een", "eetcafe", "en", "garage", "garden", "het",
        "hotel", "ijssalon", "il", "kapper", "kapsalon", "kiosk", "la", "le", "lunchroom", "museum", "market", "markt", "new", "parkeren", "parking", "pharmacy", "pizzeria",
        "restaurant", "shop", "sint", "slager", "slagerij", "slijterij", "snackbar", "st", "station", "store",
        "supermarket", "supermarkt", "t", "tankstation", "taxi", "the", "van", "winkel",
    ];

    private static readonly string[] Countries = ["NL", "NLD", "BEL", "DEU", "FRA"];

    private static readonly char[] Separators = [' ', ',', '.', '/', '\\', '-', '_', '*', '#', ':', ';', '(', ')', '\''];

    public static string? Of(BankTransaction payment) =>
        string.IsNullOrWhiteSpace(payment.CounterAccount)
        && string.IsNullOrWhiteSpace(payment.CreditorId)
        && string.IsNullOrWhiteSpace(payment.Mandate)
        && !IngCardCsv.IsRepayment(payment)
            ? Of(payment.CounterName)
            : null;

    public static string? Of(string name)
    {
        var words = Words(name).Select(Plain).ToList();
        return words.Any(word => word.Count(char.IsLetter) > 1 && !Ordinary.Contains(word))
            ? string.Join(' ', words)
            : null;
    }

    public static string Branch(string name)
    {
        var words = Said(name);
        var number = BranchAt(words);
        return string.Join(' ', (number > 0 ? words.Take(number + 1) : words).Select(Plain));
    }

    public static bool Covers(string shop, string name) =>
        name == shop
        || (name.Length > shop.Length && name.StartsWith(shop, StringComparison.Ordinal) && name[shop.Length] == ' '
            && !Ordinary.Contains(shop[(shop.LastIndexOf(' ') + 1)..]));

    public static bool Same(string one, string other) => Covers(one, other) || Covers(other, one);

    public static IReadOnlyDictionary<long, string> Group(
        IEnumerable<(long Id, BankTransaction Payment)> payments, IEnumerable<BankTransaction>? known = null)
    {
        var named = payments
            .Select(payment => (payment.Id, Name: Of(payment.Payment)))
            .Where(payment => payment.Name is not null)
            .ToList();
        var roots = (known ?? []).Select(Of).OfType<string>()
            .Concat(named.Select(payment => payment.Name!))
            .Distinct()
            .ToLookup(First);
        var shortest = named
            .Select(payment => payment.Name!)
            .Distinct()
            .ToDictionary(shop => shop, shop => roots[First(shop)]
                .Where(other => Covers(other, shop))
                .MinBy(other => other.Length)!);

        return named.ToDictionary(payment => payment.Id, payment => shortest[payment.Name!]);
    }

    public static string First(string shop) => shop.IndexOf(' ') is var space and > 0 ? shop[..space] : shop;

    public static string Titled(string shop) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(shop);

    public static string Shown(string name, string shop)
    {
        var said = Service().Replace(name.Trim(), "");
        var end = 0;
        foreach (var word in Words(name).Take(shop.Split(' ').Length))
            end = said.IndexOf(word, end, StringComparison.Ordinal) is var at and >= 0 ? at + word.Length : end;

        var words = Spaces().Replace(said[..end], " ");
        return words.Any(char.IsLower) ? words : Titled(words.ToLowerInvariant());
    }

    private static List<string> Words(string name)
    {
        var words = Said(name);
        var branch = BranchAt(words);
        if (branch > 0)
            words.RemoveRange(branch, words.Count - branch);
        while (words.Count > 1 && words[^1] is [var digit] && char.IsAsciiDigit(digit))
            words.RemoveAt(words.Count - 1);

        return words;
    }

    private static int BranchAt(List<string> words) =>
        words.Skip(1).ToList().FindIndex(word => IsNumber(word) && word.Count(char.IsDigit) > 1) + 1;

    private static List<string> Said(string name)
    {
        var said = Service().Replace(name.Trim(), "");
        var apart = said.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (apart is [.., var last] && apart.Length > 2 && Countries.Contains(last))
            said = IngCsv.WithoutPlace(last is "NL" or "NLD" ? said : string.Join(' ', apart[..^1]));

        var words = said.Split(Separators, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && Countries.Contains(words[^1]))
            words.RemoveAt(words.Count - 1);

        return words;
    }

    private static bool IsNumber(string word) => word.Count(char.IsDigit) is var digits and > 0 && digits >= word.Count(char.IsLetter);

    private static string Plain(string word)
    {
        var plain = new StringBuilder();
        foreach (var letter in word.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
                plain.Append(char.ToLowerInvariant(letter));
        }

        return plain.ToString();
    }

    [GeneratedRegex(@"^(?:(?:CCV|BCK|PAY(?:\.NL)?|SUMUP|ZETTLE|IZETTLE|IZ|SQ|MOLLIE)[ _]*\*|ZETTLE_|CCV\s|BCK\s|SUMUP\s)\s*\*?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Service();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
