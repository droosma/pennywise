using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class BankNames(TransactionStore transactions, Users users)
{
    public Naming Read()
    {
        var persons = users.Persons().Concat(users.All().Select(user => user.Name));
        var payments = transactions.Payments().Select(payment => payment.Transaction).ToList();
        return new Naming(BankWords.Household(persons, transactions.Accounts(), payments))
        {
            Parties = new PartyNames(transactions.PartyNames(), payments),
        };
    }
}
