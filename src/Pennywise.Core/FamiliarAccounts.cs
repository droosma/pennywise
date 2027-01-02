using System.Text.RegularExpressions;

namespace Pennywise.Core;

public enum FamiliarFrom { Deposits, OwnAccount, Household, User }

public sealed record Familiar(
    string Number, string Name, string Person, FamiliarFrom From, IReadOnlyList<string> BankNames, int Payments);

public sealed record UnknownAccount(string Number, string Holder, int Payments);

public sealed partial class FamiliarAccounts
{
    private const int SeenOften = 3;

    private readonly IReadOnlyDictionary<string, Familiar> _known;

    private FamiliarAccounts(
        IReadOnlyDictionary<string, Familiar> known, IReadOnlyList<UnknownAccount> unknown, IReadOnlyList<string> bankNames)
    {
        _known = known;
        Unknown = unknown;
        BankNames = bankNames;
    }

    public static FamiliarAccounts None { get; } = new(new Dictionary<string, Familiar>(), [], []);

    public IReadOnlyList<Familiar> All => _known.Values
        .Where(account => account.Payments > 0 || account.From == FamiliarFrom.User)
        .OrderByDescending(account => account.Payments)
        .ThenBy(account => account.Number, StringComparer.Ordinal)
        .ToList();

    public IReadOnlyList<UnknownAccount> Unknown { get; }

    public IReadOnlyList<string> BankNames { get; }

    public Familiar? Of(string counterAccount) => _known.GetValueOrDefault(Account.Normalize(counterAccount));

    public static bool CanBeNamed(BankTransaction payment, IReadOnlyList<Account> own)
    {
        var number = Account.Normalize(payment.CounterAccount);
        return number.Length > 0 && number.All(char.IsAsciiLetterOrDigit) && !BankWords.IsBank(payment.CounterName)
            && !own.Any(account => account.Number == number && account.Kind != AccountKind.Personal);
    }

    public static FamiliarAccounts Find(
        IReadOnlyList<string> persons, IReadOnlyList<string> signIns, IReadOnlyList<Account> own,
        IReadOnlyList<Payment> payments, IReadOnlyList<PersonAccount> answered, IReadOnlyDictionary<string, string> given)
    {
        var balances = own.Where(account => account.Kind != AccountKind.Personal).Select(account => account.Number).ToHashSet();
        var byNumber = payments
            .Select(payment => payment.Transaction)
            .ToLookup(row => Account.Normalize(row.CounterAccount));
        var known = new Dictionary<string, (string Name, string Person, FamiliarFrom From)>();

        void Add(string number, string name, string person, FamiliarFrom from)
        {
            if (number.Length > 0 && !balances.Contains(number))
                known.TryAdd(number, (name, person, from));
        }

        var shared = byNumber
            .Where(counter => counter.Any(row => BankWords.IsBank(row.CounterName)))
            .Select(counter => counter.Key)
            .ToHashSet();

        foreach (var account in own.Where(DepositFind.OfPerson))
            Add(account.Number, account.Owner, account.Owner, FamiliarFrom.OwnAccount);
        foreach (var account in answered.Where(account => !shared.Contains(account.Number)))
            Add(account.Number, account.Person, account.Person, FamiliarFrom.Deposits);
        foreach (var payment in payments)
        {
            if (payment.Parts.Select(part => part.DepositPerson).FirstOrDefault(person => person is not null) is { } depositor
                && !shared.Contains(Account.Normalize(payment.Transaction.CounterAccount)))
                Add(Account.Normalize(payment.Transaction.CounterAccount), depositor, depositor, FamiliarFrom.Deposits);
        }

        var members = persons.Concat(signIns).ToList();
        foreach (var counter in byNumber.Where(counter => 
                     counter.Key.Length > 0 && !shared.Contains(counter.Key) && !OwnAccounts.DirectDebit(counter)))
        {
            if (counter.Select(row => Member(row.CounterName, members, persons)).FirstOrDefault(found => found is not null)
                is { } member)
                Add(counter.Key, member, member, FamiliarFrom.Household);
        }

        var ofHousehold = known.Keys.ToList();
        var holders = ofHousehold.ToDictionary(number => number, number => Holders(byNumber[number]));
        var sameAs = new Dictionary<string, string>();
        foreach (var counter in byNumber.Where(counter =>
                     counter.Key.Length > 0 && !known.ContainsKey(counter.Key) && !shared.Contains(counter.Key)
                     && !balances.Contains(counter.Key) && own.All(account => account.Number != counter.Key)
                     && !OwnAccounts.DirectDebit(counter)))
        {
            var written = Holders(counter);
            if (written.Any(name => Members(name, members, persons).Count > 1))
                continue;

            var alike = ofHousehold
                .Where(number => written.Any(name => holders[number].Any(other =>
                    name.Equals(other, StringComparison.OrdinalIgnoreCase) || BankWords.SameHolder(name, other))))
                .OrderByDescending(given.ContainsKey)
                .ToList();
            if (alike.Select(number => known[number].Person).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                sameAs[counter.Key] = alike[0];
        }

        foreach (var (number, other) in sameAs)
            Add(number, known[other].Name, known[other].Person, FamiliarFrom.Household);

        foreach (var (number, name) in given.Where(one => !balances.Contains(one.Key)))
        {
            known[number] = known.TryGetValue(number, out var found)
                ? (name, found.Person, FamiliarFrom.User)
                : (name, name, FamiliarFrom.User);
        }

        foreach (var (number, other) in sameAs.Where(one => !given.ContainsKey(one.Key)))
            known[number] = known[number] with { Name = known[other].Name };

        var familiar = known.ToDictionary(account => account.Key, account => new Familiar(
            account.Key, account.Value.Name, account.Value.Person, account.Value.From,
            Holders(byNumber[account.Key]), byNumber[account.Key].Count()));
        var unknown = byNumber
            .Where(counter => counter.Count() >= SeenOften && !familiar.ContainsKey(counter.Key)
                && !OwnAccounts.DirectDebit(counter) && own.All(account => account.Number != counter.Key)
                && CanBeNamed(counter.First(), own))
            .Select(counter => new UnknownAccount(counter.Key, Holders(counter).FirstOrDefault() ?? "", counter.Count()))
            .Where(account => WrittenAsPerson().IsMatch(account.Holder))
            .OrderByDescending(account => account.Payments)
            .ThenBy(account => account.Number, StringComparer.Ordinal)
            .ToList();
        var bankNames = ofHousehold
            .SelectMany(number => familiar[number].BankNames)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new FamiliarAccounts(familiar, unknown, bankNames);
    }

    private static List<string> Holders(IEnumerable<BankTransaction> rows) =>
        rows.Select(row => Spaces().Replace(row.CounterName, " ").Trim())
            .Where(name => name.Length > 1 && !BankWords.IsBank(name))
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

    private static string? Member(string counterName, IReadOnlyList<string> members, IReadOnlyList<string> persons) =>
        Members(counterName, members, persons) is [var only] ? only : null;

    private static List<string> Members(string counterName, IReadOnlyList<string> members, IReadOnlyList<string> persons)
    {
        var name = Spaces().Replace(counterName, " ").Trim();
        if (name.Length == 0 || BankWords.IsBank(name))
            return [];

        return members
            .Where(member => BankWords.IsMember(name, member))
            .Select(found => persons.FirstOrDefault(person => found.Equals(person, StringComparison.OrdinalIgnoreCase)
                || found.StartsWith($"{person} ", StringComparison.OrdinalIgnoreCase)) ?? found)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(?:(?i:mw|mevr|mevrouw|hr|dhr|mr|mrs)\.?\s+(?:\p{L}\.?\s+)*\p{L}{2}|(?:\p{Lu}\.\s?)+\p{L}{2}|(?:\p{Lu}\s)+" +
        PaymentRequests.Surname + ")")]
    private static partial Regex WrittenAsPerson();
}
