using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record HeldPayments(Account Account, IReadOnlyList<long> LineIds, IReadOnlyList<Payment> Payments);

public sealed class OpenQuestions(
    TransactionStore transactions, TogetherProposals together, OpenProposals proposed, BalanceStore balances,
    ExtraStore extra)
{
    public IReadOnlyList<Payment> NotExpected()
    {
        var payments = transactions.Payments();
        var claimed = ExtraMoves.Claimed(extra.All(), payments, transactions.Accounts());
        return payments.Where(payment => !claimed.Contains(payment.Id)).ToList();
    }

    public IReadOnlyList<OpenPayment> Unplaced() =>
        transactions.Unplaced()
            .Select(stored => new OpenPayment(stored.Id, stored.AccountId, stored.Transaction))
            .ToList();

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
        var groups = Core.Questions.Group(Payments());
        var ready = proposed.For(groups).Where(found => proposed.Ready(found.Value)).Select(found => found.Key).ToHashSet();
        return groups.Where(question => !ready.Contains(Core.Questions.Key(question))).ToList();
    }

    public int Ready() => proposed.For(Core.Questions.Group(Payments())).Values.Count(proposed.Ready);

    public IReadOnlyList<Question> ForModel()
    {
        var quiet = WithoutModel();
        return proposed.Askable(Core.Questions.Group(Payments()))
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
            .Concat(AccountPurposes.ToAsk(NotExpected(), accounts, purposes, balances.BillsAccount)
                .Select(account => account.Id))
            .ToHashSet();
    }
}
