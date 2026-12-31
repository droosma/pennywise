using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record OwnAccountGuess(
    string Number, string Holder, int Payments, decimal In, decimal Out, IReadOnlyList<string> Descriptions,
    AccountKind Kind, string Name);

public static partial class OwnAccounts
{
    private const int ShortestIban = 15;

    public static IReadOnlyList<OwnAccountGuess> Suggest(
        IReadOnlyList<StoredTransaction> transactions, IReadOnlyList<Account> known, long? billsAccount = null)
    {
        var counters = Counters(transactions)
            .Where(counter => !NoHousehold(counter))
            .SelectMany(counter => counter, (counter, row) => (counter.Key, Row: row))
            .ToLookup(counter => counter.Key, counter => counter.Row);
        var household = counters
            .Where(counter => Savings(counter.Key) && !DirectDebit(counter))
            .SelectMany(counter => counter.Select(Holder))
            .Where(holder => holder.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var guesses = Open(counters, known)
            .Where(counter => Savings(counter.Key) || HeldBy(counter, household))
            .Select(Guess)
            .OrderByDescending(guess => guess.Payments)
            .ThenBy(guess => guess.Number, StringComparer.Ordinal)
            .ToList();

        var bills = guesses
            .Where(guess => billsAccount is null && known.All(account => account.Kind != AccountKind.Bills))
            .Where(guess => guess is { In: > 0, Out: > 0 } && TopUps(counters[guess.Number]) > 0)
            .MaxBy(guess => TopUps(counters[guess.Number]));
        return guesses.Select(guess => guess == bills ? guess with { Kind = AccountKind.Bills } : guess).ToList();
    }

    public static OwnAccountGuess? Describe(
        IReadOnlyList<StoredTransaction> transactions, IReadOnlyList<Account> known, string number)
    {
        var wanted = Account.Normalize(number);
        return Open(Counters(transactions), known).Where(counter => counter.Key == wanted).Select(Guess).SingleOrDefault();
    }

    public static OwnAccountGuess Summarize(IReadOnlyList<StoredTransaction> transactions, string number)
    {
        var wanted = Account.Normalize(number);
        return Guess(wanted, Counters(transactions)[wanted]);
    }

    public static string LastFour(string number) => number[^Math.Min(4, number.Length)..];

    public static IReadOnlySet<string> Candidates(
        IReadOnlyList<StoredTransaction> transactions, IReadOnlyList<Account> known) =>
        Open(Counters(transactions), known).Select(counter => counter.Key).ToHashSet();

    private static ILookup<string, BankTransaction> Counters(IReadOnlyList<StoredTransaction> transactions) =>
        transactions
            .Select(stored => stored.Transaction)
            .Where(row => IsNumber(Account.Normalize(row.CounterAccount)))
            .ToLookup(row => Account.Normalize(row.CounterAccount));

    private static IEnumerable<IGrouping<string, BankTransaction>> Open(
        ILookup<string, BankTransaction> counters, IReadOnlyList<Account> known) =>
        counters.Where(counter => Unknown(counter.Key, known) && !DirectDebit(counter));

    private static OwnAccountGuess Guess(IGrouping<string, BankTransaction> counter) => Guess(counter.Key, counter);

    private static OwnAccountGuess Guess(string number, IEnumerable<BankTransaction> counter)
    {
        var descriptions = MostUsed(counter.Select(row => row.Description.Trim()));
        return new OwnAccountGuess(
            number,
            MostUsed(counter.Select(Holder)).FirstOrDefault() ?? "",
            counter.Count(),
            counter.Where(row => row.Amount > 0).Sum(row => row.Amount),
            -counter.Where(row => row.Amount < 0).Sum(row => row.Amount),
            descriptions,
            AccountKind.Pot,
            MostUsed(counter.Select(BankWords.WordsWithoutDue)).FirstOrDefault() ?? LastFour(number));
    }

    private static List<string> MostUsed(IEnumerable<string> texts) =>
        texts
            .Where(text => text.Length > 0)
            .GroupBy(text => text, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

    private static bool IsNumber(string number) => number.Length > 0 && number.All(char.IsAsciiLetterOrDigit);

    private static bool Savings(string number) => number.Length is > 0 and < ShortestIban
        && (char.IsAsciiDigit(number[0]) || char.IsAsciiLetter(number[0]) && number.Length > 6)
        && number.Skip(1).All(char.IsAsciiDigit);

    private static bool Unknown(string number, IReadOnlyList<Account> known) =>
        known.All(account => Account.Normalize(account.Number) != number);

    internal static bool DirectDebit(IEnumerable<BankTransaction> rows) =>
        rows.Any(row => !string.IsNullOrWhiteSpace(row.CreditorId) || !string.IsNullOrWhiteSpace(row.Mandate)
            || row.Method.Contains("incasso", StringComparison.OrdinalIgnoreCase));

    private static bool NoHousehold(IEnumerable<BankTransaction> rows) =>
        rows.Any(row => row.Method.Contains("Pakketkosten", StringComparison.OrdinalIgnoreCase))
        || rows.All(row => row.Amount > 0 && row.Method.Contains("iDEAL", StringComparison.OrdinalIgnoreCase));

    private static bool HeldBy(IEnumerable<BankTransaction> rows, HashSet<string> household)
    {
        var holders = rows.Select(Holder).Where(holder => holder.Length > 0).ToList();
        return holders.Count > 0 && holders.All(household.Contains);
    }

    private static string Holder(BankTransaction row) => Spaces().Replace(row.CounterName, " ").Trim();

    private static int TopUps(IEnumerable<BankTransaction> rows) => rows.Count(row => TopUp().IsMatch(row.Description));

    [GeneratedRegex("aanvul|aangevuld|top.?up", RegexOptions.IgnoreCase)]
    private static partial Regex TopUp();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
