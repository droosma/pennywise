using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record PaymentRequest(string Person, string Reason)
{
    public bool ReasonLeads { get; init; }
}

public static partial class PaymentRequests
{
    private const string Iban = @"[A-Z]{2}\d{2}[A-Z]{4}\d{10}";

    internal const string Surname =
        @"(?:(?i:van|de|den|der|ter|ten|het|'t|op|in)\s+)*\p{Lu}[\p{L}'’]+" +
        @"(?:(?:\s*-\s*|\s+)(?:(?i:van|de|den|der|ter|ten)\s+)*\p{Lu}[\p{L}'’]+)*";

    private const string Initials = @"(?:\p{Lu}\.\s?|\p{Lu}\s)";

    private const string Person =
        @"(?:(?i:hr|dhr|mw|mevr|mevrouw)\.?\s+" + Initials + "*|" + Initials + @"+|\p{Lu}\p{Ll}+\s+)" + Surname;

    private const string Titles = "(?i:hr|dhr|mw|mevr|mevrouw|mr|mrs)";

    private const string Joins =
        @"(?:\s+(?i:eo|e/o|en/of|en|&|cj)\s+|\s*,\s*(?=" + Titles + @"\b|(?:\p{Lu}\.\s?)+\p{L}))";

    internal static IReadOnlyList<string> Persons(string written) => Regex.Split(written, Joins);

    public static PaymentRequest? Of(BankTransaction payment)
    {
        if (!BankWords.IsBank(payment.CounterName))
            return null;

        var said = BankWords.WithoutNoise(payment);
        var startsWithVan = StartsWithVan().IsMatch(said);
        if (startsWithVan && AfterVan(said) is { } request)
            return request;

        if (NameNumberReason().Match(BankWords.Spaced(payment.Description)) is { Success: true } coded)
            return new PaymentRequest(coded.Groups["name"].Value.Trim(), BankWords.Tidied(coded.Groups["reason"].Value));

        return startsWithVan ? null : ReasonThenName(said);
    }

    private static PaymentRequest? ReasonThenName(string said)
    {
        foreach (var van in Van().Matches(said).Reverse())
        {
            var reason = said[..van.Index];
            var name = said[(van.Index + van.Length)..];
            if (FullName().IsMatch(name) && !EndsInInitial().IsMatch(reason))
                return new PaymentRequest(name.Trim(), BankWords.Tidied(reason));
        }

        return null;
    }

    private static PaymentRequest? AfterVan(string said)
    {
        var start = StartsWithVan().Match(said).Length;
        foreach (Match later in LaterVan().Matches(said, start))
        {
            var behind = said[(later.Index + later.Length)..];
            if (WrittenAsName(behind))
            {
                return new PaymentRequest(Ordinary(behind), BankWords.Tidied(said[..later.Index]))
                {
                    ReasonLeads = true,
                };
            }
        }

        var rest = said[start..];
        return WrittenAsName(rest) ? new PaymentRequest(Ordinary(rest), "") : null;
    }

    private static bool WrittenAsName(string written) =>
        OnlyName().IsMatch(written) && Persons(written).All(person => OnePerson(person).Marked);

    private static string Ordinary(string written)
    {
        var parts = Regex.Split(written, "(" + Joins + ")");
        return string.Concat(parts.Select((part, index) => index % 2 == 0 ? OnePerson(part).Name : part));
    }

    private static (string Name, bool Marked) OnePerson(string written)
    {
        var words = written.Replace(".", ". ").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var title = words.Count > 1 && Title().IsMatch(words[0]) ? Capital(words[0].ToLowerInvariant()) : null;
        if (title is not null)
            words.RemoveAt(0);

        var initials = new List<char>();
        while (words.Count > 1 && Letter().IsMatch(words[0]))
        {
            initials.Add(words[0][0]);
            words.RemoveAt(0);
        }

        if (initials.Count == 0 && words.Count > 1 && Together(words[0], words.Skip(1)))
        {
            initials.AddRange(words[0]);
            words.RemoveAt(0);
        }

        var behind = new List<char>();
        while (initials.Count == 0 && words.Count > 1 && Letter().IsMatch(words[^1]))
        {
            behind.Insert(0, words[^1][0]);
            words.RemoveAt(words.Count - 1);
        }

        initials.AddRange(behind);
        var named = words.Select(word => word.Any(char.IsUpper) && word.Any(char.IsLower) ? word
            : Particle().IsMatch(word) ? word.ToLowerInvariant()
            : Capital(word.ToLowerInvariant()));
        var start = string.Concat(initials.Select(letter => $"{char.ToUpperInvariant(letter)}."));
        var name = string.Join(' ', new[] { title, start }.Concat(named).Where(part => !string.IsNullOrEmpty(part)));
        return (name, title is not null || initials.Count > 0);
    }

    private static bool Together(string word, IEnumerable<string> rest)
    {
        if (word.Length is < 2 or > 4 || !word.All(char.IsLetter) || Particle().IsMatch(word))
            return false;

        var vowelless = word.IndexOfAny("aeiouyAEIOUY".ToCharArray()) < 0;
        return word.All(char.IsUpper)
            ? vowelless || word.Length == 2 || rest.Any(other => other.Any(char.IsLower))
            : vowelless && word.All(char.IsLower);
    }

    private static string Capital(string word) =>
        Start().Replace(word, match => match.Value.ToUpperInvariant());

    [GeneratedRegex(@"^(?i:van)\s+")]
    private static partial Regex StartsWithVan();

    [GeneratedRegex(@"(?<=\s)(?i:van)\s+")]
    private static partial Regex LaterVan();

    [GeneratedRegex(@"^\p{L}[\p{L}.,'’&/ -]*$")]
    private static partial Regex OnlyName();

    [GeneratedRegex("^" + Titles + @"\.?$")]
    private static partial Regex Title();

    [GeneratedRegex(@"^\p{L}\.?$")]
    private static partial Regex Letter();

    [GeneratedRegex("^(?:van|de|den|der|ter|ten|het|'t|op|in)$", RegexOptions.IgnoreCase)]
    private static partial Regex Particle();

    [GeneratedRegex(@"(?<![\p{L}'’])\p{Ll}")]
    private static partial Regex Start();

    [GeneratedRegex(@"^(?<name>[^\d]+?)\s*" + Iban + @"\s*\d+\s*(?<reason>.*?)\s*" + Iban + "$")]
    private static partial Regex NameNumberReason();

    [GeneratedRegex(@"(?<![\p{L}\p{Nd}])(?i:van)\s+")]
    private static partial Regex Van();

    [GeneratedRegex("^" + Person + "(?:" + Joins + Person + ")?$")]
    private static partial Regex FullName();

    [GeneratedRegex(@"(?<![\p{L}\p{Nd}])(?:\p{Lu}|" + Titles + @")\.?\s*$")]
    private static partial Regex EndsInInitial();
}
