using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record HeldPayments(Account Account, IReadOnlyList<long> LineIds, IReadOnlyList<Payment> Payments);

public sealed record Hints(
    IReadOnlyDictionary<long, StoredTransaction> With, IReadOnlyDictionary<long, string> Deposits, IReadOnlyDictionary<long, Proposal> Ready,
    IReadOnlySet<long> Held)
{
    public int ReadyQuestions { get; init; }

    public int TogetherGroups { get; init; }

    public bool IsPaired(long id) => With.ContainsKey(id) || Deposits.ContainsKey(id);

    public bool IsAsked(long id) => !IsPaired(id) && !Ready.ContainsKey(id) && !Held.Contains(id);
}

public sealed class OpenQuestions(
    TransactionStore transactions, TogetherProposals together, OpenProposals proposed, BalanceStore balances)
{
    public IReadOnlyList<OpenPayment> Unplaced() =>
        transactions.Unplaced()
            .Select(stored => new OpenPayment(stored.Id, stored.AccountId, stored.Transaction))
            .ToList();

    public IReadOnlyList<OpenPayment> Payments() => Without(together.Read(), HeldIds());

    private List<OpenPayment> Without(Proposed pairs, IReadOnlySet<long> held)
    {
        var paired = pairs.Payments.ToHashSet();
        return Unplaced().Where(payment => !paired.Contains(payment.Id) && !held.Contains(payment.Id)).ToList();
    }

    private HashSet<long> HeldIds() => AccountPurposes.Held(
        transactions.Payments(), transactions.Accounts(), transactions.Purposes(), balances.BillsAccount).ToHashSet();

    public IReadOnlyList<Question> Group(IEnumerable<OpenPayment> payments) =>
        Core.Questions.Group(payments, Unplaced());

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

    public IReadOnlyList<Question> All()
    {
        var open = Unplaced();
        return Core.Questions.Group(open, open);
    }

    public Hints Hints()
    {
        var proposals = together.Read();
        var held = HeldIds();
        var groups = Group(Without(proposals, held));
        var ready = proposed.For(groups).Where(found => proposed.Ready(found.Value)).ToDictionary();
        return new Hints(
            proposals.ToSettle
                .SelectMany(pair => pair.Others.Select(other => (other.Id, With: pair.Payment)).Prepend((pair.Payment.Id, With: pair.Others[0])))
                .Concat(proposals.Moved.SelectMany(moved => moved.Transfers
                    .Select(transfer => (transfer.Payment.Id, With: moved.Payment))
                    .Prepend((moved.Payment.Id, With: moved.Transfers[0].Payment))))
                .DistinctBy(one => one.Id)
                .ToDictionary(one => one.Id, one => one.With),
            proposals.Deposits.SelectMany(person => person.Deposits.Select(deposit => (deposit.Payment.Id, deposit.Person)))
                .DistinctBy(one => one.Id)
                .ToDictionary(one => one.Id, one => one.Person),
            groups
                .Select(question => (question, Thought: ready.GetValueOrDefault(Core.Questions.Key(question))))
                .Where(one => one.Thought is not null)
                .SelectMany(one => one.question.Payments.Select(payment => (payment.Id, Thought: one.Thought!)))
                .ToDictionary(one => one.Id, one => one.Thought),
            held)
        {
            ReadyQuestions = ready.Count,
            TogetherGroups = proposals.Count,
        };
    }

    public IReadOnlyList<Question> Questions()
    {
        var groups = Group(Payments());
        var ready = proposed.For(groups).Where(found => proposed.Ready(found.Value)).Select(found => found.Key).ToHashSet();
        return groups.Where(question => !ready.Contains(Core.Questions.Key(question))).ToList();
    }

    public int Ready() => proposed.For(Group(Payments())).Values.Count(proposed.Ready);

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
