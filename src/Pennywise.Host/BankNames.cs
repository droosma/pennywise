using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class BankNames(TransactionStore transactions, Users users)
{
    public Naming Read()
    {
        var persons = users.Persons().ToList();
        var signIns = users.All().Select(user => user.Name).ToList();
        var accounts = transactions.Accounts();
        var payments = transactions.Payments();
        var rows = payments.Select(payment => payment.Transaction).ToList();
        return new Naming(BankWords.Household(persons.Concat(signIns), accounts, rows))
        {
            Own = accounts,
            Parties = new PartyNames(transactions.PartyNames(), rows),
            Familiar = FamiliarAccounts.Find(
                persons, signIns, accounts, payments, transactions.PersonAccounts(), transactions.FamiliarNames()),
        };
    }

    public (bool Saved, string Message) NameAccount(string? number, string? name, string userId)
    {
        var wanted = Account.Normalize(number ?? "");
        var own = transactions.Accounts();
        var given = BankWords.Cut(name?.Trim() ?? "", BankWords.LongestTitle);
        var had = transactions.FamiliarNames().ContainsKey(wanted);
        if (!had && !transactions.Payments().Select(payment => payment.Transaction).Any(payment =>
                Account.Normalize(payment.CounterAccount) == wanted && FamiliarAccounts.CanBeNamed(payment, own)))
        {
            return (false, "This account cannot get a name. Nothing is saved.");
        }

        transactions.NameFamiliarAccount(wanted, given, userId);
        if (given.Length > 0)
            return (true, $"Saved: the account is now called {given}.");
        if (!had)
            return (true, "Nothing changed: there was no name here to take away.");

        return (true, Read().Familiar.Of(wanted) is { } still
            ? $"Saved: your name is taken away. The account is still called {still.Name}."
            : "Saved: your name is taken away.");
    }
}
