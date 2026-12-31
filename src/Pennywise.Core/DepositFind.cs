namespace Pennywise.Core;

public sealed record FoundDeposit(StoredTransaction Payment, string Person, DateOnly Month, bool NearShare, bool OwnCost);

public static class DepositFind
{
    public static IReadOnlyList<FoundDeposit> Among(IReadOnlyList<StoredTransaction> all, IEnumerable<long> open,
        IReadOnlyList<Account> own, IReadOnlyList<PersonAccount> known, IReadOnlyList<string> persons,
        Func<DateOnly, IReadOnlyList<Share>> shares, Func<DateOnly, IReadOnlyList<OwnCosts>> ownCosts)
    {
        var wanted = open.ToHashSet();
        var ownNumbers = own.Select(account => Account.Normalize(account.Number)).ToHashSet();
        var byParty = all.ToLookup(Number);
        var found = new List<FoundDeposit>();
        foreach (var payment in all.Where(payment => wanted.Contains(payment.Id)))
        {
            var number = Number(payment);
            if (number.Length == 0 || ownNumbers.Contains(number) || PersonOf(payment, known, persons) is not { } person)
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

    private static string? PersonOf(StoredTransaction payment, IReadOnlyList<PersonAccount> known,
        IReadOnlyList<string> persons)
    {
        var number = Number(payment);
        if (known.FirstOrDefault(account => account.Number == number) is { } kept)
            return kept.Person;

        var named = persons.Where(person => Settlements.Mentions(payment.Transaction.CounterName, person)).ToList();
        return named is [var only] ? only : null;
    }

    private static string Number(StoredTransaction payment) => Account.Normalize(payment.Transaction.CounterAccount);
}
