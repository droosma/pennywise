using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model;

namespace Pennywise.Host;

public sealed class OpenProposals(
    ProposalStore proposals, BudgetStore budget, TransactionStore transactions, TimeProvider time, DepositReader deposits,
    ProposingModel? model = null)
{
    public string? ModelName => model?.Name;

    public IReadOnlyList<Question> Askable(IReadOnlyList<Question> questions)
    {
        var household = FromHousehold();
        return questions
            .Where(question => !question.Payments.Any(payment => household(payment.Transaction)))
            .ToList();
    }

    public IReadOnlyList<Payment> Sendable(IReadOnlyList<Payment> placed)
    {
        var household = FromHousehold();
        return placed.Where(payment => !household(payment.Transaction)).ToList();
    }

    private Func<BankTransaction, bool> FromHousehold()
    {
        var payers = deposits.Payers();
        return row => row.Amount > 0 && payers(row).Count > 0;
    }

    public IReadOnlyDictionary<string, Proposal> For(IReadOnlyList<Question> questions)
    {
        if (model is null)
            return new Dictionary<string, Proposal>();

        var lines = budget.Lines();
        var today = BudgetForms.Today(time);
        var stored = proposals.Stored(questions.Select(Questions.Key).ToList());
        return Askable(questions)
            .Select(question => (Question: question, Key: Questions.Key(question)))
            .Where(item => stored.TryGetValue(item.Key, out var found)
                && found.Model == model.Name && found.Language == PaymentPrompt.Language && !found.Declined
                && Approval.Fits(found.Proposal, item.Question, lines, today))
            .ToDictionary(item => item.Key, item => stored[item.Key].Proposal);
    }

    public bool Ready(Proposal proposal) => proposal.Chance >= model?.Limit;

    public IReadOnlyDictionary<string, Proposal> ReadyFor(IReadOnlyList<Question> questions)
    {
        var ready = For(questions).Where(found => Ready(found.Value)).ToDictionary();
        if (ready.Count == 0)
            return ready;

        var lines = budget.Lines();
        var known = Suggestions.Of(transactions.Payments());
        foreach (var question in questions.Where(question => known.For(question, lines) is not null))
            ready.Remove(Questions.Key(question));

        return ready;
    }

    public IReadOnlyList<Approval> Approvals(IReadOnlyList<Question> questions)
    {
        var found = ReadyFor(questions);
        var lines = budget.Lines();
        return questions
            .Select(question => (Question: question, Proposal: found.GetValueOrDefault(Questions.Key(question))))
            .Where(item => item.Proposal is not null)
            .Select(item => Approval.Of(item.Question, item.Proposal!, lines, $"Proposed by {ModelName}"))
            .ToList();
    }
}
