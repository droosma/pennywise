using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class OpenQuestions(TransactionStore transactions)
{
    public IReadOnlyList<OpenPayment> Payments() =>
        transactions.Unplaced()
            .Select(stored => new OpenPayment(stored.Id, stored.AccountId, stored.Transaction))
            .ToList();

    public int Count() => Questions.Group(Payments()).Count + Bills.OpenQuestions(transactions.Payments());
}
