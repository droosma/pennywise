using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record HeldPayments(Account Account, IReadOnlyList<long> LineIds, IReadOnlyList<Payment> Payments);

public sealed class OpenQuestions(
    TransactionStore transactions, TogetherProposals together, OpenProposals proposed, BalanceStore balances)
{
    public IReadOnlyList<OpenPayment> Unplaced() =>
        transactions.Unplaced()
            .Select(stored => new OpenPayment(stored.Id, stored.AccountId, stored.Transaction))
            .ToList();

    public IReadOnlyList<Question> Group(IEnumerable<OpenPayment> open) =>
        Core.Questions.Group(open, transactions.Payments().Select(payment => payment.Transaction));

    public IReadOnlyList<OpenPayment> Payments()
    {
        var elsewhere = together.Read().Payments.ToHashSet();
        elsewhere.UnionWith(AccountPurposes.Held(
            transactions.Payments(), transactions.Accounts(), transactions.Purposes(), balances.BillsAccount));
        return Unplaced().Where(payment => !elsewhere.Contains(payment.Id)).ToList();
    }

    public IReadOnlyList<HeldPayments> Held()
    {
        var accounts = transactions.Accounts();
        var payments = transactions.Payments();
        return AccountPurposes.Active(transactions.Purposes(), accounts, balances.BillsAccount)
            .Where(purpose => purpose is { LineIds.Count: > 0, Shops: ShopsAnswer.Unanswered })
            .Select(purpose => new HeldPayments(
                accounts.Single(account => account.Id == purpose.AccountId), purpose.LineIds,
                AccountPurposes.Open(payments, purpose.AccountId)))
            .Where(held => held.Payments.Count > 0)
            .ToList();
    }

    public IReadOnlyList<Question> Questions()
    {
        var groups = Group(Payments());
        var ready = proposed.ReadyFor(groups);
        return groups.Where(question => !ready.ContainsKey(Core.Questions.Key(question))).ToList();
    }

    public int Ready() => proposed.ReadyFor(Group(Payments())).Count;

    public IReadOnlyList<Question> ForModel()
    {
        var quiet = WithoutModel();
        return proposed.Askable(Group(Payments()))
            .Where(question => !question.Payments.Any(payment => quiet.Contains(payment.AccountId))
                && !IngCardCsv.IsRepayment(question.Latest.Transaction))
            .ToList();
    }

    public IReadOnlyList<Payment> Examples()
    {
        var quiet = WithoutModel();
        return proposed.Sendable(transactions.Payments().Where(payment => !quiet.Contains(payment.AccountId)).ToList());
    }

    public int ToDo() => transactions.Payments().Count(payment => payment.ToDo);

    private HashSet<long> WithoutModel()
    {
        var purposes = transactions.Purposes();
        var accounts = transactions.Accounts();
        return AccountPurposes.Active(purposes, accounts, balances.BillsAccount)
            .Where(purpose => purpose.LineIds.Count > 0)
            .Select(purpose => purpose.AccountId)
            .Concat(AccountPurposes.ToAsk(transactions.Payments(), accounts, purposes, balances.BillsAccount)
                .Select(account => account.Id))
            .ToHashSet();
    }
}
