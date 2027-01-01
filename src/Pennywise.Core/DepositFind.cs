using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record FoundDeposit(StoredTransaction Payment, string Person, DateOnly Month, bool NearShare, bool OwnCost);

public static partial class DepositFind
{
    public static IReadOnlyList<FoundDeposit> Among(IReadOnlyList<StoredTransaction> all, IEnumerable<long> open,
        IReadOnlyList<Account> own, IReadOnlyList<PersonAccount> known, IReadOnlyList<string> persons,
        IEnumerable<string> signIns, Func<DateOnly, IReadOnlyList<Share>> shares, Func<DateOnly, IReadOnlyList<OwnCosts>> ownCosts, HouseholdMonths? months = null)
    {
        var wanted = open.ToHashSet();
        var ownNumbers = own.Where(account => !OfPerson(account))
            .Select(account => Account.Normalize(account.Number)).ToHashSet();
        known = Known(own, known);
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
            if (DepositMatch.For(payment, party, own, accounts, shares, ownCosts, months) is not var (_, month))
                continue;

            var sameMonth = party
                .Where(other => DepositMatch.MonthOf(other.Transaction.Date, other.Transaction.Description, months) == month)
                .ToList();
            var nearShare = DepositMatch.For(payment, sameMonth, own, accounts, shares, _ => [], months) is not null;
            found.Add(new FoundDeposit(payment, person, month, nearShare,
                !nearShare && DepositMatch.For(payment, sameMonth, own, accounts, shares, ownCosts, months) is not null));
        }

        return found;
    }

    public static bool OfPerson(Account account) =>
        account.Kind == AccountKind.Personal && account.Owner != BudgetView.Joint;

    public static IReadOnlyList<PersonAccount> Known(IReadOnlyList<Account> own, IReadOnlyList<PersonAccount> answered) =>
        own.Where(OfPerson)
            .Select(account => new PersonAccount(Account.Normalize(account.Number), account.Owner))
            .Concat(answered)
            .ToList();

    public static IReadOnlyList<string> Payers(BankTransaction row, IReadOnlyList<PersonAccount> known,
        IReadOnlyList<string> persons, IReadOnlySet<string> surnames)
    {
        var number = Account.Normalize(row.CounterAccount);
        if (known.FirstOrDefault(account => account.Number == number) is { } kept)
            return [kept.Person];

        var names = Couple().Split(row.CounterName).Select(Spaced).ToList();
        var shared = SurnamesOf(names[^1]).FirstOrDefault();
        var found = new HashSet<string>();
        var named = false;
        var unread = false;
        foreach (var name in names)
        {
            var mentioned = persons.Where(person => Settlements.Mentions(name, person)).ToList();
            if (mentioned.Count > 0)
            {
                named = true;
                found.UnionWith(mentioned);
                continue;
            }

            var full = Initials().IsMatch(name) ? $"{name} {shared}" : name;
            if (Settlements.ByInitial(full, persons) is not { } written)
                unread = true;
            else if (Parts(written.Surname).Any(surnames.Contains))
                found.UnionWith(written.Persons);
        }

        return unread && !named ? [] : persons.Where(found.Contains).ToList();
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
            .SelectMany(SurnamesOf)
            .SelectMany(Parts)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SurnamesOf(string name)
    {
        if (Settlements.ByInitial(name, []) is var (_, surname))
            return [surname];

        var words = Title().Replace(name, "").Split(' ', 2);
        return words.Length == 2 ? [words[1], words[1].Split(' ')[^1]] : [];
    }

    private static IEnumerable<string> Parts(string surname) =>
        Hyphen().Split(surname).Where(part => part.Length > 1);

    private static string Spaced(string text) => Spaces().Replace(text, " ").Trim();

    private static string Number(StoredTransaction payment) => Account.Normalize(payment.Transaction.CounterAccount);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s*-\s*")]
    private static partial Regex Hyphen();

    [GeneratedRegex(@"^(?:(?:mw|mevr|mevrouw|hr|dhr|mr|mrs)\.?\s+)?\p{Lu}(?:(?:\.\s*|\s+)\p{Lu})*\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex Initials();

    [GeneratedRegex(@"\ben/of\b|\ben\b|&|\be/o\b", RegexOptions.IgnoreCase)]
    private static partial Regex Couple();

    [GeneratedRegex(@"^(?:mw|mevr|mevrouw|hr|dhr|mr|mrs)\.?\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Title();
}
