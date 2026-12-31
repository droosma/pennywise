using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record Readable(string Title, string Line, string Original)
{
    public string Due { get; init; } = "";
}

public sealed record Naming(IReadOnlyList<string> Household)
{
    public static Naming None { get; } = new([]);

    public PartyNames Parties { get; init; } = PartyNames.None;

    public Readable Of(BankTransaction payment) => BankWords.Of(payment, Household, Parties.Of(payment)?.Name);
}

public static partial class BankWords
{
    public const int LongestTitle = 40;
    public const int LongestLine = 80;

    private const string Edges = " -–:;,./|*+=";

    private static readonly SearchValues<char> Signs = SearchValues.Create("?!#$*=_~^<>{}[]|\\");

    public static Readable Of(BankTransaction payment, IReadOnlyList<string> household, string? given = null)
    {
        var (words, due) = Read(payment);
        if (given is not null)
        {
            var said = words.Equals(given, StringComparison.OrdinalIgnoreCase) ? "" : words;
            return new Readable(given, Short(said, due), payment.Description) { Due = due };
        }

        var name = Spaced(payment.CounterName);
        var own = IsHousehold(payment, name, household);
        var fromWords = false;
        var fromCreditor = false;
        string title;
        if (name.Length > 0 && !own)
            title = name;
        else if (words.Length > 0)
            (title, fromWords) = (words, true);
        else if (!string.IsNullOrWhiteSpace(payment.CreditorId) && (own || name.Length == 0))
            (title, fromCreditor) = ($"Direct debit of {payment.CreditorId.Trim()}", true);
        else
            title = name.Length > 0 ? name
                : payment.CounterAccount.Length > 0 ? payment.CounterAccount
                : "Unknown party";

        var shown = fromCreditor ? title : Cut(title, LongestTitle);
        var rest = !fromWords ? words : words.Length > shown.Length ? words[shown.Length..].Trim(Edges.ToCharArray()) : "";
        if (rest.Equals(shown, StringComparison.OrdinalIgnoreCase))
            rest = "";

        return new Readable(shown, Short(rest, due), payment.Description) { Due = due };
    }

    public static string Words(BankTransaction payment)
    {
        var (words, due) = Read(payment);
        return Joined(words, due);
    }

    public static string ShortWords(BankTransaction payment)
    {
        var (words, due) = Read(payment);
        return Short(words, due);
    }

    public static string WordsWithoutDue(BankTransaction payment) => Read(payment).Words;

    public static string WithoutCodes(string text, IReadOnlyList<string?> codes) =>
        Spaced(Labelled().Replace(Removed(Spaced(text), codes),
                match => match.Value.Any(char.IsDigit) ? " " : match.Value))
            .Trim(Edges.ToCharArray());

    public static string? CompanyName(BankTransaction payment, IReadOnlyList<string> household)
    {
        var name = Spaced(payment.CounterName);
        return name.Length > 0 && !IsHousehold(payment, name, household) ? Cut(name, LongestTitle) : null;
    }

    public static IReadOnlyList<string> Household(
        IEnumerable<string> persons, IReadOnlyList<Account> own, IEnumerable<BankTransaction> payments)
    {
        var numbers = own.Select(account => Account.Normalize(account.Number)).ToHashSet();
        return persons
            .Concat(payments
                .Where(payment => numbers.Contains(Account.Normalize(payment.CounterAccount)))
                .Select(payment => payment.CounterName))
            .Select(Spaced)
            .Where(name => name.Length > 1)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string Cut(string text, int most)
    {
        if (text.Length <= most)
            return text;

        var space = text.LastIndexOf(' ', most);
        return (space > 0 ? text[..space] : text[..most]).TrimEnd(Edges.ToCharArray());
    }

    private static bool IsHousehold(BankTransaction payment, string name, IReadOnlyList<string> household)
    {
        if (household.Any(member => member.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return true;

        var members = household.Select(NameParts).Where(parts => parts.Count > 0).ToList();
        var written = NameParts(name);
        if (members.Any(parts => InitialsAndSurname(written, parts)))
            return true;

        if (!OwnAccounts.DirectDebit([payment]))
            return false;

        if (members.Any(parts => parts.Count > 1 && Same(written, parts.Skip(1))))
            return true;

        var words = written.Where(part => part.Length > 1).ToList();
        var known = members.SelectMany(parts => parts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return words.Count > 0 && words.All(known.Contains) && members.Any(parts => written.Any(part =>
            part.Equals(parts[0], StringComparison.OrdinalIgnoreCase)
            || (part.Length == 1 && parts[0].StartsWith(part, StringComparison.OrdinalIgnoreCase))));
    }

    private static bool InitialsAndSurname(List<string> written, List<string> member)
    {
        var initials = written.TakeWhile(part => part.Length == 1).Count();
        return member.Count > 1 && initials > 0
            && member[0].StartsWith(written[0], StringComparison.OrdinalIgnoreCase)
            && Same(written.Skip(initials), member.Skip(1));
    }

    private static bool Same(IEnumerable<string> one, IEnumerable<string> other) =>
        one.SequenceEqual(other, StringComparer.OrdinalIgnoreCase);

    private static List<string> NameParts(string name) =>
        NamePart().Matches(name)
            .Select(match => match.Value)
            .Where(part => !Address().IsMatch(part))
            .ToList();

    private static (string Words, string Due) Read(BankTransaction payment) =>
        Read(payment.Description, Codes(payment));

    public static IReadOnlyList<string?> Codes(BankTransaction payment) => [payment.Mandate, payment.Reference, payment.CreditorId];

    private static (string Words, string Due) Read(string text, IReadOnlyList<string?> codes)
    {
        var due = "";
        var left = DueDate().Replace(Spaced(text), match =>
        {
            if (DateOnly.TryParseExact(match.Groups["date"].Value.Replace('/', '-').Replace('.', '-'), "d-M-yyyy",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                due = $"due {date.ToString("d MMMM", CultureInfo.InvariantCulture)}";
            }

            return " ";
        });
        left = Removed(left, codes);
        left = Iban().Replace(left, " ");
        left = WebAddress().Replace(left, " ");
        left = Pointer().Replace(left, " ");
        left = EmptyBrackets().Replace(left, " ");
        left = Tax().Replace(left, " ");
        left = PostalCode().Replace(left, " ");
        left = Labelled().Replace(left, " ");
        left = MonthAgainstWord().Replace(left, " ");
        var words = string.Join(' ', left.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !IsCode(word) && !IsScrambled(word))
                .Select(Quiet))
            .Trim(Edges.ToCharArray());
        words = EmptyLabel().Replace(words, "").Trim(Edges.ToCharArray());
        return (words.Length > 0 ? char.ToUpperInvariant(words[0]) + words[1..] : "", due);
    }

    private static string Removed(string text, IReadOnlyList<string?> codes) =>
        codes.OfType<string>()
            .Where(code => code.Length >= 4)
            .OrderByDescending(code => code.Length)
            .Aggregate(text, (left, code) => Regex.Replace(left,
                $@"(?<![\p{{L}}\p{{Nd}}]){Regex.Escape(code)}(?![\p{{L}}\p{{Nd}}])", " ",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static bool IsCode(string word)
    {
        var digits = word.Count(char.IsDigit);
        var letters = word.Count(char.IsLetter);
        return digits >= 4 || (digits > 0 && digits >= letters) || (digits == 0 && letters == 0 && word != "&");
    }

    private static bool IsScrambled(string word)
    {
        var inner = word.TrimEnd('?', '!');
        return inner.Any(char.IsLetter) && inner.Any(char.IsDigit) && inner.AsSpan().IndexOfAny(Signs) >= 0;
    }

    private static string Quiet(string word) =>
        word.Count(char.IsLetter) > 1 && word.Where(char.IsLetter).All(char.IsUpper) ? word.ToLowerInvariant() : word;

    private static string Joined(string words, string due) =>
        string.Join(", ", new[] { words, due }.Where(part => part.Length > 0));

    private static string Short(string words, string due)
    {
        var room = due.Length > 0 ? LongestLine - due.Length - 2 : LongestLine;
        return Joined(Cut(words, room), due);
    }

    private static string Spaced(string text) => Spaces().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex NamePart();

    [GeneratedRegex("^(?:hr|dhr|mw|mevr|mevrouw|mr|mrs|en|eo|of|cj)$", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\b(?:vvd|vervaldatum|vervaldag)\b\.?\s*:?\s*(?<date>\d{1,2}[-/.]\d{1,2}[-/.]\d{4})",
        RegexOptions.IgnoreCase)]
    private static partial Regex DueDate();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z]{2}\d{2}(?: ?[A-Z]{4})?(?: ?\d){7,26}(?![A-Za-z0-9])")]
    private static partial Regex Iban();

    private const string Domain = @"(?:nl|com|eu|org|net|be|info|uk|fr|io|biz|app|shop|online|ch|lu|dk|(?-i:de|DE|nu|NU))";

    private const string Start =
        @"(?<![\p{L}\p{Nd}])(?:h ?t ?t ?p(?: ?s)?\s*:?\s*/\s*/\s*(?:w ?w ?w\s*\.\s*)?|w ?w ?w\s*\.\s*)";

    private const string Bare = @"(?<![\p{L}\p{Nd}@._-])[a-z0-9-]{2,}";

    private const string WebHost =
        @"(?:" + Start + @"\S*?(?:(?:\s*\.\s*" + Domain + @"|\s+(?:nl|com|eu|org|net))\b(?:/\S*?)?)?|" +
        Bare + @"(?:\.[a-z0-9-]+)*\." + Domain + @"(?![\p{L}\p{Nd}@])(?:/\S*?)?|" +
        Bare + @" \.(?:nl|com)(?![\p{L}\p{Nd}@])(?:/\S*?)?|" +
        Bare + @" ?\. ?" + Domain + @"/\S*?|" +
        @"\b(?:https?|www)\b)" +
        @"(?=[.,;:!?)]*(?:\s|$))";

    private const string Lead =
        @"(?:\b(?:kijk|zie|ga\s+naar|bezoek|visit|(?:voor|for)\s+(?:meer|more)|" +
        @"(?:meer|more)\s+(?:info(?:rmatie|rmation)?|uitleg))\b[^.!?]*?|\binfo(?:rmatie)?\b\s*:?\s*)";

    private const string Tail =
        @"(?:\s+(?:voor|for)\s+(?:(?:meer|more|alle|uw|de)\s+)?" +
        @"(?:info(?:rmatie|rmation)?|uitleg|details|voorwaarden|verbruik)\b(?:\s+over\b[^.!?]*(?=[.!?]))?)?";

    [GeneratedRegex(Lead + "?" + WebHost + Tail, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"\b(?:kijk|zie)\s+voor\b.*?[.!?](?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Pointer();

    [GeneratedRegex(@"\(\s*\)")]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"(?<=\p{Ll})(?=(?:JAN|FEB|MRT|MAART|APR|MEI|JUNI?|JULI?|AUG|SEPT?|OKT|NOV|DEC)(?!\p{L}))")]
    private static partial Regex MonthAgainstWord();

    [GeneratedRegex(@"(?:(?<![^\s,;.])(?:adres|periode|datum|betreft|omschrijving|t/m)(?![\p{L}\p{Nd}])[\s:.,;-]*)+$",
        RegexOptions.IgnoreCase)]
    private static partial Regex EmptyLabel();

    [GeneratedRegex(
        @"(?:\b(?:incl|excl)(?:usief)?\.?\s*)?\bBTW\b(?:\s*:)?(?:\s*\d+(?:[.,]\d+)?\s*%)?(?:\s*:)?(?:\s*(?:€|EUR\b))?" +
        @"(?:\s*\d[\d.]*(?:,\d{2})?)?(?:\s*(?:€|EUR\b))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex Tax();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[1-9]\d{3} ?[A-Z]{2}(?![A-Za-z0-9])")]
    private static partial Regex PostalCode();

    [GeneratedRegex(
        @"\b(?:(?:betalings|machtigings)?kenmerk|(?:factuur|klant|verzamel|polis|relatie|machtigings) ?(?:nr|nummer)|" +
        @"machtiging|mandaat|incassant|referentie)(?:id|nr|nummer)?\b\.?(?: ?(?:id|nr|nummer)\b\.?)? ?:? ?(?:[^\s\d]*\d\S*(?: |$))*",
        RegexOptions.IgnoreCase)]
    private static partial Regex Labelled();
}
