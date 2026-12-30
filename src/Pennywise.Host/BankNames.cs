using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class BankNames(TransactionStore transactions, Users users)
{
    public Naming Read()
    {
        var persons = users.Persons().Concat(users.All().Select(user => user.Name));
        var household = BankWords.Household(
            persons, transactions.Accounts(), transactions.Payments().Select(payment => payment.Transaction));
        return new Naming(transactions.PartyNames(), household);
    }
}
