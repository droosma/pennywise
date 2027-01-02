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
        "hotel", "il", "kiosk", "la", "le", "market", "markt", "new", "parkeren", "parking", "pharmacy", "pizzeria",
        "restaurant", "shop", "sint", "slager", "slagerij", "slijterij", "snackbar", "st", "station", "store",
        "supermarket", "supermarkt", "t", "tankstation", "the", "van", "winkel",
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

    public static bool Covers(string shop, string name) =>
        name == shop
        || (name.Length > shop.Length && name.StartsWith(shop, StringComparison.Ordinal) && name[shop.Length] == ' '
            && !Ordinary.Contains(shop[(shop.LastIndexOf(' ') + 1)..]));

    public static bool Same(string one, string other) => Covers(one, other) || Covers(other, one);

    public static IReadOnlyDictionary<long, string> Group(IEnumerable<(long Id, BankTransaction Payment)> payments)
    {
        var named = payments
            .Select(payment => (payment.Id, Name: Of(payment.Payment), In: payment.Payment.Amount > 0))
            .Where(payment => payment.Name is not null)
            .ToList();
        var shortest = named
            .Select(payment => (payment.In, Name: payment.Name!))
            .Distinct()
            .GroupBy(shop => (shop.In, First: First(shop.Name)))
            .SelectMany(alike => alike.Select(shop => (Shop: shop, Root: alike
                .Where(other => Covers(other.Name, shop.Name))
                .MinBy(other => other.Name.Length).Name)))
            .ToDictionary(found => found.Shop, found => found.Root);

        return named.ToDictionary(payment => payment.Id, payment => shortest[(payment.In, payment.Name!)]);
    }

    public static string First(string shop) => shop.IndexOf(' ') is var space and > 0 ? shop[..space] : shop;

    public static string Titled(string shop) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(shop);

    public static string Shown(string name, string shop)
    {
        var words = string.Join(' ', Words(name).Take(shop.Split(' ').Length));
        return words.Any(char.IsLower) ? words : Titled(words.ToLowerInvariant());
    }

    private static List<string> Words(string name)
    {
        var said = Service().Replace(name.Trim(), "");
        var apart = said.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (apart is [.., var last] && apart.Length > 2 && Countries.Contains(last))
            said = IngCsv.WithoutPlace(last is "NL" or "NLD" ? said : string.Join(' ', apart[..^1]));

        var words = said.Split(Separators, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && Countries.Contains(words[^1]))
            words.RemoveAt(words.Count - 1);

        var branch = words.Skip(1).ToList().FindIndex(word => IsNumber(word) && word.Count(char.IsDigit) > 1) + 1;
        if (branch > 0)
            words.RemoveRange(branch, words.Count - branch);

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
}
