using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record Readable(string Title, string Line, string Original);

public sealed record Naming(IReadOnlyDictionary<string, string> Given, IReadOnlyList<string> Household)
{
    public static Naming None { get; } = new(new Dictionary<string, string>(), []);

    public string? GivenTo(BankTransaction payment) =>
        BankWords.PartyKey(payment) is { } key ? Given.GetValueOrDefault(key) : null;

    public string? GivenToAccount(string number) => Given.GetValueOrDefault(BankWords.AccountKey(number));

    public Readable Of(BankTransaction payment) => BankWords.Of(payment, GivenTo(payment), Household);
}

public static partial class BankWords
{
    public const int LongestTitle = 40;
    public const int LongestLine = 80;

    private const string Edges = " -–:;,./|*+=";

    public static Readable Of(BankTransaction payment, string? givenName, IReadOnlyList<string> household)
    {
        var (words, due) = Read(payment);
        var name = Spaced(payment.CounterName);
        var own = IsHousehold(payment, name, household);
        var fromWords = false;
        var fromCreditor = false;
        string title;
        if (!string.IsNullOrWhiteSpace(givenName))
            title = givenName.Trim();
        else if (name.Length > 0 && !own)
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

        return new Readable(shown, Short(rest, due), payment.Description);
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

    public static string? PartyKey(BankTransaction payment)
    {
        if (!string.IsNullOrWhiteSpace(payment.CreditorId))
            return $"creditor:{payment.CreditorId.Trim().ToUpperInvariant()}";

        return Account.Normalize(payment.CounterAccount).Length > 0 ? AccountKey(payment.CounterAccount) : null;
    }

    public static string AccountKey(string number) => $"account:{Account.Normalize(number)}";

    public static IReadOnlyDictionary<string, string> WithAccountNames(
        IReadOnlyDictionary<string, string> given, IReadOnlyList<BankTransaction> payments)
    {
        var names = new Dictionary<string, string>(given);
        var accounts = CompaniesByAccount(payments).ToList();
        foreach (var account in accounts)
        {
            if (given.TryGetValue(account.Key, out var name) && OnlyCompany(account) is { } company)
                names.TryAdd(company, name);
        }

        foreach (var account in accounts)
        {
            if (SharedName(names, account) is { } name)
                names.TryAdd(account.Key, name);
        }

        return names;
    }

    public static IReadOnlyList<string> KeysToName(
        BankTransaction payment, string name, IReadOnlyDictionary<string, string> given,
        IReadOnlyList<BankTransaction> payments)
    {
        if (PartyKey(payment) is not { } key)
            return [];

        var accounts = CompaniesByAccount(payments).ToList();
        var account = accounts.FirstOrDefault(account => account.Key == key);
        if (account is null)
        {
            return [key, .. accounts
                .Where(other => given.ContainsKey(other.Key) && OnlyCompany(other) == key)
                .Select(other => other.Key)];
        }

        var companies = account.Distinct().ToList();
        var blank = string.IsNullOrWhiteSpace(name);
        if (companies.Count == 1)
            return blank || given.ContainsKey(key) ? [key, .. companies] : companies;

        if (SharedName(given, companies) is null)
            return [key];

        if (blank)
            return [key, .. companies];

        return given.ContainsKey(key) ? [key] : companies;
    }

    public static bool SeveralCompaniesShare(BankTransaction payment, IReadOnlyList<BankTransaction> payments) =>
        CompaniesByAccount(payments)
            .Any(account => account.Key == PartyKey(payment) && account.Distinct().Count() > 1);

    private static IEnumerable<IGrouping<string, string>> CompaniesByAccount(IReadOnlyList<BankTransaction> payments) =>
        payments
            .Where(payment => !string.IsNullOrWhiteSpace(payment.CreditorId)
                && Account.Normalize(payment.CounterAccount).Length > 0)
            .GroupBy(payment => AccountKey(payment.CounterAccount), payment => PartyKey(payment)!);

    private static string? OnlyCompany(IEnumerable<string> companies) =>
        companies.Distinct().ToList() is [var company] ? company : null;

    private static string? SharedName(IReadOnlyDictionary<string, string> given, IEnumerable<string> companies) =>
        companies.Select(given.GetValueOrDefault).Distinct().ToList() is [var name] ? name : null;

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

        if (!OwnAccounts.DirectDebit([payment]))
            return false;

        var members = household.Select(NameParts).Where(parts => parts.Count > 0).ToList();
        var written = NameParts(name);
        var words = written.Where(part => part.Length > 1).ToList();
        var known = members.SelectMany(parts => parts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return words.Count > 0 && words.All(known.Contains) && members.Any(parts => written.Any(part =>
            part.Equals(parts[0], StringComparison.OrdinalIgnoreCase)
            || (part.Length == 1 && parts[0].StartsWith(part, StringComparison.OrdinalIgnoreCase))));
    }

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
        left = Tax().Replace(left, " ");
        left = PostalCode().Replace(left, " ");
        left = Labelled().Replace(left, " ");
        var words = string.Join(' ', left.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !IsCode(word))
                .Select(Quiet))
            .Trim(Edges.ToCharArray());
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

    [GeneratedRegex("^(?:hr|dhr|mw|mevr|mevrouw|mr|mrs|en|eo|cj)$", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\b(?:vvd|vervaldatum|vervaldag)\b\.?\s*:?\s*(?<date>\d{1,2}[-/.]\d{1,2}[-/.]\d{4})",
        RegexOptions.IgnoreCase)]
    private static partial Regex DueDate();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z]{2}\d{2}(?: ?[A-Z]{4})?(?: ?\d){7,26}(?![A-Za-z0-9])")]
    private static partial Regex Iban();

    [GeneratedRegex(
        @"(?:\b(?:incl|excl)(?:usief)?\.?\s*)?\bBTW\b(?:\s*:)?(?:\s*\d+(?:[.,]\d+)?\s*%)?(?:\s*:)?(?:\s*(?:€|EUR\b))?" +
        @"(?:\s*\d[\d.]*(?:,\d{2})?)?(?:\s*(?:€|EUR\b))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex Tax();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[1-9]\d{3} ?[A-Z]{2}(?![A-Za-z0-9])")]
    private static partial Regex PostalCode();

    [GeneratedRegex(
        @"\b(?:(?:betalings|machtigings)?kenmerk|(?:factuur|klant|verzamel|polis|relatie|machtigings) ?(?:nr|nummer)|" +
        @"machtiging|mandaat|incassant|referentie)\b\.?(?: ?(?:id|nr|nummer)\b\.?)? ?:? ?(?:[^\s\d]*\d\S*(?: |$))*",
        RegexOptions.IgnoreCase)]
    private static partial Regex Labelled();
}
