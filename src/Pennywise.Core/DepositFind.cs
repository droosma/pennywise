using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record FoundDeposit(StoredTransaction Payment, string Person, DateOnly Month, bool NearShare, bool OwnCost);

public static partial class DepositFind
{
    public static IReadOnlyList<FoundDeposit> Among(IReadOnlyList<StoredTransaction> all, IEnumerable<long> open,
        IReadOnlyList<Account> own, IReadOnlyList<PersonAccount> known, IReadOnlyList<string> persons,
        IEnumerable<string> signIns, Func<DateOnly, IReadOnlyList<Share>> shares, Func<DateOnly, IReadOnlyList<OwnCosts>> ownCosts)
    {
        var wanted = open.ToHashSet();
        var ownNumbers = own.Select(account => Account.Normalize(account.Number)).ToHashSet();
        var byParty = all.ToLookup(Number);
        var surnames = Surnames(signIns, all.Select(payment => payment.Transaction), own);
        var found = new List<FoundDeposit>();
        foreach (var payment in all.Where(payment => wanted.Contains(payment.Id)))
        {
            var number = Number(payment);
            if (number.Length == 0 || ownNumbers.Contains(number) || Payers(payment.Transaction, known, persons, surnames) is not [var person])
                continue;

            var accounts = new[] { new PersonAccount(number, person) };
            var party = byParty[number].ToList();
            if (DepositMatch.For(payment, party, own, accounts, shares, ownCosts) is not var (_, month))
                continue;

            var sameMonth = party
                .Where(other => DepositMatch.MonthOf(other.Transaction.Date, other.Transaction.Description) == month)
                .ToList();
            var nearShare = DepositMatch.For(payment, sameMonth, own, accounts, shares, _ => []) is not null;
            found.Add(new FoundDeposit(payment, person, month, nearShare,
                !nearShare && DepositMatch.For(payment, sameMonth, own, accounts, shares, ownCosts) is not null));
        }

        return found;
    }

    public static IReadOnlyList<string> Payers(BankTransaction row, IReadOnlyList<PersonAccount> known,
        IReadOnlyList<string> persons, IReadOnlySet<string> surnames)
    {
        var number = Account.Normalize(row.CounterAccount);
        if (known.FirstOrDefault(account => account.Number == number) is { } kept)
            return [kept.Person];

        var named = persons.Where(person => Settlements.Mentions(row.CounterName, person)).ToList();
        if (named.Count > 0)
            return named;

        return Settlements.ByInitial(Spaced(row.CounterName), persons) is var (fitting, surname)
            && Parts(surname).Any(surnames.Contains)
                ? fitting
                : [];
    }

    public static IReadOnlySet<string> Surnames(
        IEnumerable<string> signIns, IEnumerable<BankTransaction> payments, IReadOnlyList<Account> own)
    {
        var numbers = own.Select(account => Account.Normalize(account.Number)).ToHashSet();
        return signIns
            .Concat(payments
                .Where(payment => numbers.Contains(Account.Normalize(payment.CounterAccount)))
                .Select(payment => payment.CounterName))
            .SelectMany(name => Couple().Split(name))
            .Select(Spaced)
            .Select(SurnameOf)
            .SelectMany(Parts)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string SurnameOf(string name)
    {
        if (Settlements.ByInitial(name, []) is var (_, surname))
            return surname;

        var words = Title().Replace(name, "").Split(' ', 2);
        return words.Length == 2 ? words[1] : "";
    }

    private static IEnumerable<string> Parts(string surname) =>
        surname.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => part.Length > 1);

    private static string Spaced(string text) => Spaces().Replace(text, " ").Trim();

    private static string Number(StoredTransaction payment) => Account.Normalize(payment.Transaction.CounterAccount);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\ben\b|&|\be/o\b", RegexOptions.IgnoreCase)]
    private static partial Regex Couple();

    [GeneratedRegex(@"^(?:mw|mevr|mevrouw|hr|dhr|mr|mrs)\.?\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Title();
}
