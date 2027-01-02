using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record Readable(string Title, string Line, string Original)
{
    public string Due { get; init; } = "";

    public string Account { get; init; } = "";

    public string Arrow { get; init; } = "";

    public string Person { get; init; } = "";

    public bool ShowsLine { get; init; }

    public string Below => ShowsLine ? Line : Due;
}

public sealed record Naming(IReadOnlyList<string> Household)
{
    public static Naming None { get; } = new([]);

    public PartyNames Parties { get; init; } = PartyNames.None;

    public FamiliarAccounts Familiar { get; init; } = FamiliarAccounts.None;

    public IReadOnlyList<Account> Own { get; init; } = [];

    public Readable Of(BankTransaction payment)
    {
        var number = Account.Normalize(payment.CounterAccount);
        var familiar = Familiar.Of(number);
        var other = familiar?.Name ?? (number != Account.Normalize(payment.Account)
            ? Own.FirstOrDefault(account => account.Number == number)?.Name
            : null);
        var read = Parties.Of(payment)?.Name is { } given ? BankWords.Of(payment, Household, given)
            : other is not null ? BankWords.Between(payment, other, familiar is not null)
            : Asked(payment) ?? Interest(payment) ?? BankWords.Of(payment, Household, null, Familiar.BankNames);
        return other is null
            ? read
            : read with
            {
                Account = other,
                Arrow = payment.Amount < 0 ? "→" : "←",
                Person = familiar?.Person ?? "",
            };
    }

    public string OtherSide(BankTransaction payment)
    {
        var read = Of(payment);
        if (read.Account.Length == 0 || read.Title != BankWords.Towards(payment.Amount, read.Account))
            return read.Title;

        var holder = BankWords.Spaced(payment.CounterName);
        return holder.Length > 0 && Familiar.Of(payment.CounterAccount) is { From: not FamiliarFrom.User }
            ? BankWords.Cut(holder, BankWords.LongestTitle)
            : read.Account;
    }

    public Readable Of(Question question)
    {
        var latest = question.Latest.Transaction;
        var read = Of(latest);
        var all = question.Payments.Select(payment => Of(payment.Transaction)).ToList();
        if (all.All(one => one.Title.Equals(read.Title, StringComparison.OrdinalIgnoreCase)))
        {
            if (!read.ShowsLine || all.All(one => one.Line.Equals(read.Line, StringComparison.OrdinalIgnoreCase)))
                return read;

            var start = read.Line.Split(" · ")[0];
            var line = all.All(one => one.Line.Split(" · ")[0] == start) ? start : "";
            return read with { Line = line, ShowsLine = line.Length > 0 };
        }

        var title = read.Account.Length > 0 ? BankWords.Towards(latest.Amount, read.Account) : Common(question);
        return read with { Title = title, Line = "", Due = "", ShowsLine = false };
    }

    private string Common(Question question)
    {
        var said = question.Payments.Select(payment => BankWords.Said(payment.Transaction)).ToList();
        if (said[0].Length > 0 && said.All(one => one.Equals(said[0], StringComparison.OrdinalIgnoreCase)))
            return BankWords.Cut(said[0], BankWords.LongestTitle);

        var latest = question.Latest.Transaction;
        var name = BankWords.Spaced(latest.CounterName);
        if (name.Length == 0)
            return latest.CounterAccount.Length > 0 ? latest.CounterAccount : "Unknown party";

        if (!Ours(latest, name))
            return BankWords.Cut(name, BankWords.LongestTitle);

        var shared = BankWords.Shared(said);
        return shared.Length > 0 && !Ours(latest, shared) ? BankWords.Cut(shared, BankWords.LongestTitle)
            : OwnAccounts.DirectDebit([latest]) ? "Direct debit"
            : "Payment";
    }

    private bool Ours(BankTransaction payment, string name) =>
        BankWords.IsHousehold(payment, name, Household)
        || Familiar.BankNames.Any(known => BankWords.SamePerson(name, known));

    private Readable? Asked(BankTransaction payment)
    {
        if (PaymentRequests.Of(payment) is not { } request)
            return null;

        var persons = PaymentRequests.Persons(request.Person);
        if (Known(persons) is var (label, person))
            return Labelled(payment, request.Reason, label, person);

        var done = payment.Amount > 0 ? "paid your request" : "you paid a request";
        var crowded = request.ReasonLeads || persons.Count > 1 || request.Person.Length > BankWords.LongestTitle;
        if (crowded && request.Reason.Length > 0)
        {
            var read = Labelled(payment, request.Reason, BankWords.Cut(persons[0], BankWords.LongestTitle), request.Person);
            var line = read.Line.Length > 0 ? $"{done} · {read.Line}" : done;
            return read with { Line = BankWords.Cut(line, BankWords.LongestLine), ShowsLine = true };
        }

        return new Readable(
            BankWords.Cut(request.Person.Length > BankWords.LongestTitle ? persons[0] : request.Person, BankWords.LongestTitle),
            BankWords.Cut(request.Reason.Length > 0 ? $"{done} · {request.Reason}" : done, BankWords.LongestLine),
            payment.Description)
        {
            Person = request.Person,
            ShowsLine = true,
        };
    }

    private (string Label, string Person)? Known(IReadOnlyList<string> persons)
    {
        foreach (var name in persons)
        {
            var accounts = Familiar.All
                .Where(account => account.BankNames.Any(known => BankWords.SamePerson(name, known)))
                .ToList();
            var members = Household
                .Where(member => BankWords.IsMember(name, member))
                .Select(found => Household.FirstOrDefault(one =>
                    found.StartsWith($"{one} ", StringComparison.OrdinalIgnoreCase)) ?? found)
                .ToList();
            var fitting = accounts.Select(account => account.Person)
                .Concat(members.Where(member => !BankWords.IsPersonName(member)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (fitting.Count > 1)
                continue;

            if (accounts.Count > 0)
                return (accounts[0].Name, accounts[0].Person);

            if (fitting.Concat(members).FirstOrDefault() is { } person)
                return (person, person);
        }

        return null;
    }

    private static Readable Labelled(BankTransaction payment, string reason, string label, string person)
    {
        var said = reason.Length > 0 ? char.ToUpperInvariant(reason[0]) + reason[1..] : "";
        var title = said.Length > 0
            ? BankWords.Cut(said, BankWords.LongestTitle)
            : BankWords.Towards(payment.Amount, label);
        var rest = said.Length > title.Length ? said[title.Length..].Trim() : "";
        return new Readable(title, BankWords.Cut(rest, BankWords.LongestLine), payment.Description)
        {
            Account = label,
            Arrow = payment.Amount < 0 ? "→" : "←",
            Person = person,
        };
    }

    private Readable? Interest(BankTransaction payment)
    {
        var fromBank = BankWords.IsBank(payment.CounterName)
            || (payment.CounterName.Trim().Length == 0 && payment.CounterAccount.Trim().Length == 0);
        if (!fromBank || !string.IsNullOrWhiteSpace(payment.CreditorId) || !BankWords.OnlyInterest(payment))
            return null;

        var paidFrom = Account.Normalize(payment.Account);
        var account = Own.FirstOrDefault(own => own.Number == paidFrom)?.Name ?? "";
        return new Readable("Interest", account, payment.Description) { ShowsLine = account.Length > 0 };
    }
}

public static partial class BankWords
{
    public const int LongestTitle = 40;
    public const int LongestLine = 80;

    private const string Edges = " -–:;,./|*+=";
    private const string Mark = "\u0001";

    private static readonly string[] Services = ["PayPal", "Mollie", "Adyen", "Buckaroo"];

    private static readonly SearchValues<char> Signs = SearchValues.Create("?!#$*=_~^<>{}[]|\\");

    public static Readable Of(
        BankTransaction payment, IReadOnlyList<string> household, string? given = null,
        IReadOnlyList<string>? familiar = null)
    {
        var (words, due) = Read(payment);
        var service = ServiceOnly(payment);
        if (given is not null)
        {
            var said = words.Equals(given, StringComparison.OrdinalIgnoreCase) ? "" : words;
            return new Readable(given, Short(said, due), payment.Description) { Due = due };
        }

        var name = Spaced(payment.CounterName);
        var own = IsHousehold(payment, name, household)
            || (familiar ?? []).Any(known => SamePerson(name, known));
        var fromWords = false;
        var fromCreditor = false;
        string title;
        if (service is not null && (own || name.Length == 0 || IsBank(name)))
            (title, words) = (service, "");
        else if (name.Length > 0 && !own && !(words.Length > 0 && IsBank(name)))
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

    public static string Towards(decimal amount, string other) => $"{(amount < 0 ? "To" : "From")} {other}";

    public static Readable Between(BankTransaction payment, string other, bool familiar)
    {
        var (words, due) = Read(payment);
        var holder = Spaced(payment.CounterName);
        var said = ServiceOnly(payment) is { } service ? service
            : SamePerson(words, holder) || (familiar && words.Equals(holder, StringComparison.OrdinalIgnoreCase))
            ? ""
            : words;
        var title = said.Length > 0 ? Cut(said, LongestTitle) : Towards(payment.Amount, other);
        var rest = said.Length > title.Length && title.Length > 0 ? said[title.Length..].Trim(Edges.ToCharArray()) : "";
        return new Readable(title, Short(rest, due), payment.Description) { Due = due };
    }

    private static string? ServiceOnly(BankTransaction payment)
    {
        var named = Service().Matches(payment.Description);
        if (named.Count == 0 || Service().Replace(payment.Description, " ").Any(char.IsLetter))
            return null;

        return Services.First(service => service.Equals(named[0].Value, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsBank(string name) => Bank().IsMatch(WithoutSigns(name));

    private static string WithoutSigns(string name)
    {
        var letters = name.Normalize(NormalizationForm.FormD)
            .Where(sign => CharUnicodeInfo.GetUnicodeCategory(sign) != UnicodeCategory.NonSpacingMark);
        var plain = Spaced(NameSigns().Replace(string.Concat(letters), " "));
        return Spaced(CompanyKind().Replace(plain, " "));
    }

    public static bool OnlyInterest(BankTransaction payment)
    {
        var words = Read(payment).Words;
        return InterestWord().IsMatch(words) && InterestAndPeriod().IsMatch(words);
    }

    public static bool IsMember(string name, string member)
    {
        if (member.Equals(name, StringComparison.OrdinalIgnoreCase))
            return true;

        var parts = NameParts(member);
        return parts.Count > 0 && InitialsAndSurname(NameParts(name), parts);
    }

    internal static string Tidied(string text) => Quieted(Cleaned(text, []).Left);

    internal static string WithoutNoise(BankTransaction payment) =>
        string.Join(' ', Spaced(Cleaned(payment.Description, Codes(payment)).Left).Split(' ')
                .Where(word => word == "-" || (!IsCode(word) && !IsScrambled(word))))
            .Trim(Edges.ToCharArray());

    internal static bool SamePerson(string one, string other) => SameHolder(one, other) || SameHolder(other, one);

    private static bool SameHolder(string written, string known)
    {
        var one = NameParts(written);
        var other = NameParts(known);
        var initials = one.TakeWhile(part => part.Length == 1).Count();
        var knownInitials = other.TakeWhile(part => part.Length == 1).Count();
        if (initials == 0 || knownInitials == 0 || initials == one.Count
            || !one.Take(initials).Zip(other.Take(knownInitials))
                .All(pair => pair.First.Equals(pair.Second, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var surname = one.Skip(initials).ToList();
        var full = other.Skip(knownInitials).ToList();
        if (surname.Count > full.Count || !Same(surname.SkipLast(1), full.Take(surname.Count - 1)))
            return false;

        var last = full[surname.Count - 1];
        return last.Equals(surname[^1], StringComparison.OrdinalIgnoreCase)
            || (last.StartsWith(surname[^1], StringComparison.OrdinalIgnoreCase)
                && surname.SkipLast(1).Any(part => !Particle().IsMatch(part)));
    }

    internal static string Shared(IReadOnlyList<string> said)
    {
        var words = said.Select(text => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var shared = string.Join(' ', words[0]
            .Where(word => word.Any(char.IsLetter) && !Particle().IsMatch(word)
                && words.All(other => other.Contains(word, StringComparer.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        return shared.Length > 0 ? char.ToUpperInvariant(shared[0]) + shared[1..] : "";
    }

    internal static bool IsPersonName(string name)
    {
        var parts = NameParts(name);
        var initials = parts.TakeWhile(part => part.Length == 1).Count();
        return initials > 0 && initials < parts.Count;
    }

    internal static string Said(BankTransaction payment)
    {
        if (OnlyInterest(payment))
            return "Interest";

        var words = Spaced(Month().Replace(Read(payment).Words, " ")).Trim(Edges.ToCharArray());
        return words.Length > 0 ? char.ToUpperInvariant(words[0]) + words[1..] : "";
    }

    internal static string RuleWords(BankTransaction payment) =>
        OnlyInterest(payment) ? InterestWord().Match(Read(payment).Words).Value : Said(payment);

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

    internal static bool IsHousehold(BankTransaction payment, string name, IReadOnlyList<string> household)
    {
        if (household.Any(member => member.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return true;

        var members = household.Select(NameParts).Where(parts => parts.Count > 0).ToList();
        var written = NameParts(name);
        if (members.Any(parts => InitialsAndSurname(written, parts)))
            return true;

        if (!OwnAccounts.DirectDebit([payment]))
            return false;

        if (members.Any(parts => EndsName(parts, written)))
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
        return initials > 0 && EndsName(member, written.Skip(initials).ToList())
            && written.Take(initials).Zip(member.Take(member.Count - written.Count + initials))
                .All(pair => pair.Second.StartsWith(pair.First, StringComparison.OrdinalIgnoreCase));
    }

    private static bool EndsName(List<string> member, List<string> surname) =>
        surname.Count > 0 && surname.Count < member.Count && Same(surname, member.TakeLast(surname.Count));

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
        var (left, due) = Cleaned(text, codes);
        var words = Quieted(left);
        return (words.Length > 0 ? char.ToUpperInvariant(words[0]) + words[1..] : "", due);
    }

    private static string Quieted(string left) =>
        Spaced(string.Join(' ', left.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !IsCode(word) && !IsScrambled(word))
                .Select(Quiet)))
            .Trim(Edges.ToCharArray());

    private static (string Left, string Due) Cleaned(string text, IReadOnlyList<string?> codes)
    {
        var due = "";
        var left = DueDate().Replace(WithoutEmptyLabels(WithoutAddresses(Spaced(text))), match =>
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
        left = EmptyBrackets().Replace(left, " ");
        left = Tax().Replace(left, " ");
        left = PostalCode().Replace(left, " ");
        left = Labelled().Replace(left, " ");
        left = MonthAgainstWord().Replace(left, " ");
        return (left, due);
    }

    private static string WithoutAddresses(string text)
    {
        var marked = WebAddress().Replace(text, Mark);
        marked = Pointer().Replace(marked, " ");
        return LeadingPhrase().Replace(marked, " ").Replace(Mark, " ");
    }

    private static string WithoutEmptyLabels(string text)
    {
        var cased = text.Any(char.IsLower);
        while (EmptyLabel().Match(text) is { Success: true } last
            && (last.Value.Contains(':') || (cased && char.IsUpper(last.Value[0]))))
        {
            text = text[..last.Index];
        }

        return text;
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
        if (inner.AsSpan().IndexOfAny(Signs) < 0)
            return false;

        var digits = inner.Where(char.IsLetterOrDigit).Select(char.IsDigit).ToList();
        return digits.Zip(digits.Skip(1)).Count(pair => pair.First != pair.Second) >= 3;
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

    internal static string Spaced(string text) => Spaces().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[.,()\[\]]")]
    private static partial Regex NameSigns();

    [GeneratedRegex(@"\b(?:s ?a ?r ?l|s ?c ?a|et cie|b ?v|n ?v|u ?a|europe|ltd|uab)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CompanyKind();

    [GeneratedRegex(
        @"^(?:(?:Stichting(?: Derdengelden)?|Cooperatie(?:ve)?|Koninklijke) )?(?:AAB (?:\p{L}+ )*INZ )?" +
        @"(?:(?-i:ING)|ING(?= Bank\b)|Rabo(?:bank)?|Knab|bunq|SNS|ASN|ABN AMRO|Triodos|RegioBank|(?:de )?Volksbank|" +
        @"Revolut|N26|(?:Van )?Lanschot(?: Kempen)?|NIBC|Voorbeeldbank|Testbank|Tikkie|Mollie|Adyen|Buckaroo|PayPal|Betaalverzoek)" +
        @"(?: (?:Bank|Payments|Betaalverzoek|Tikkie|Nederland))*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Bank();

    [GeneratedRegex(@"\b(?:rente|creditrente|debetrente|spaarrente|interest)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InterestWord();

    [GeneratedRegex(
        @"^(?:(?:rente|creditrente|debetrente|spaarrente|interest|spaarrekening|savings|periode|period|kwartaal|quarter|" +
        @"maand|month|jaar|year|januari|februari|maart|april|mei|juni|juli|augustus|september|oktober|november|december|" +
        @"january|february|march|may|june|july|august|october|jan|feb|mrt|mar|apr|jun|jul|aug|sept?|okt|oct|nov|dec|" +
        @"over|van|per|tm|t/m|tot|de|het|uw|ontvangen|bijgeschreven|for|of|the|on|your)(?![\p{L}\p{Nd}])[^\p{L}]*)+$",
        RegexOptions.IgnoreCase)]
    private static partial Regex InterestAndPeriod();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex NamePart();

    [GeneratedRegex(@"(?<!\p{L})(?:paypal|mollie|adyen|buckaroo)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex Service();

    [GeneratedRegex("^(?:van|de|den|der|ter|ten|het|t|op|in)$", RegexOptions.IgnoreCase)]
    private static partial Regex Particle();

    [GeneratedRegex(
        @"\b(?:januari|februari|maart|april|mei|juni|juli|augustus|september|oktober|november|december|january|february|" +
        @"march|may|june|july|august|october|jan|feb|mrt|mar|apr|jun|jul|aug|sept?|okt|oct|nov|dec)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Month();

    [GeneratedRegex("^(?:hr|dhr|mw|mevr|mevrouw|mr|mrs|en|eo|of|cj)$", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\b(?:vvd|vervaldatum|vervaldag)\b\.?\s*:?\s*(?<date>\d{1,2}[-/.]\d{1,2}[-/.]\d{4})",
        RegexOptions.IgnoreCase)]
    private static partial Regex DueDate();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z]{2}\d{2}(?: ?[A-Z]{4})?(?: ?\d){7,26}(?![A-Za-z0-9])")]
    private static partial Regex Iban();

    private const string Start =
        @"(?<![\p{L}\p{Nd}])(?:h ?t ?t ?p(?: ?s)?\s*:?\s*/\s*/\s*(?:w ?w ?w\s*\.\s*)?|w ?w ?w\s*\.\s*)";

    private const string Ending = @"(?!(?-i:[A-Z][a-z]+))(?:nl|com|eu|org|net)(?![\p{L}\p{Nd}-])";

    private const string Closing = @".!?:)\]}>""'»”’";

    private const string Stop = @"(?=[" + Closing + @"]*(?:[\s,;]|$))";

    private const string Path = @"(?:[/?#](?:[^\s,;]*[^\s,;" + Closing + @"])?)?";

    private const string Dot = @"\s*\.(?!\s+(?-i:\p{Lu}))\s*";

    private const string WebHost =
        Start + @"(?:[a-z0-9-]+(?:" + Dot + @"[a-z0-9-]+)*?" + Dot + Ending + Path + @"|(?<!\.\s)[^\s,;]*?" + Stop + @")|" +
        @"(?<![\p{L}\p{Nd}@._-])[a-z0-9-]+(?:\.[a-z0-9-]+)*\." + Ending + Path + Stop + @"|" +
        @"\b(?:https?|www)\b" + Stop;

    [GeneratedRegex(WebHost, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"\b(?:kijk|zie)\s+voor\b.*?(?:\x01|[.!?](?=\s|$))", RegexOptions.IgnoreCase)]
    private static partial Regex Pointer();

    [GeneratedRegex(
        @"(?<![\p{L}\p{Nd}])(?:meer info(?:rmatie)?|more info(?:rmation)?|zie|see|kijk op|ga naar|lees meer op)" +
        @"(?: (?:op|at|via)(?![\p{L}\p{Nd}]))?\s*:?\s*\x01",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingPhrase();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]|<\s*>|""\s*""|'\s*'")]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"(?<=\p{Ll})(?=(?:JAN|FEB|MRT|MAART|APR|MEI|JUNI?|JULI?|AUG|SEPT?|OKT|NOV|DEC)(?!\p{L}))")]
    private static partial Regex MonthAgainstWord();

    [GeneratedRegex(
        @"(?<![^\s,;.])(?<label>adres|periode|datum|betreft|omschrijving|t/m)(?![\p{L}\p{Nd}])[\s:.,;-]*$",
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
