using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class BankNames(TransactionStore transactions, Users users)
{
    public Naming Read()
    {
        var persons = users.Persons().Concat(users.All().Select(user => user.Name));
        var payments = transactions.Payments().Select(payment => payment.Transaction).ToList();
        var household = BankWords.Household(persons, transactions.Accounts(), payments);
        return new Naming(BankWords.WithAccountNames(transactions.PartyNames(), payments), household);
    }
}
