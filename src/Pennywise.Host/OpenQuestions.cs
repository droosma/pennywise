using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class OpenQuestions(TransactionStore transactions, TogetherProposals together, OpenProposals proposed)
{
    public IReadOnlyList<OpenPayment> Unplaced() =>
        transactions.Unplaced()
            .Select(stored => new OpenPayment(stored.Id, stored.AccountId, stored.Transaction))
            .ToList();

    public IReadOnlyList<OpenPayment> Payments()
    {
        var elsewhere = together.Read().Payments.ToHashSet();
        return Unplaced().Where(payment => !elsewhere.Contains(payment.Id)).ToList();
    }

    public IReadOnlyList<Question> Questions()
    {
        var groups = Core.Questions.Group(Payments());
        var ready = proposed.For(groups).Where(found => proposed.Ready(found.Value)).Select(found => found.Key).ToHashSet();
        return groups.Where(question => !ready.Contains(Core.Questions.Key(question))).ToList();
    }

    public int Ready() => proposed.For(Core.Questions.Group(Payments())).Values.Count(proposed.Ready);

    public IReadOnlyList<Question> ForModel() => proposed.Askable(Core.Questions.Group(Payments()));

    public IReadOnlyList<Payment> Examples() => proposed.Sendable(transactions.Payments());

    public int Count() => Questions().Count + Bills.Differences(transactions.Payments()).Count;
}
