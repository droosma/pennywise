using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model;

namespace Pennywise.Host;

public sealed class OpenProposals(
    ProposalStore proposals, BudgetStore budget, TimeProvider time, DepositReader deposits, ProposingModel? model = null)
{
    public string? ModelName => model?.Name;

    public IReadOnlyList<Question> Askable(IReadOnlyList<Question> questions)
    {
        var payers = deposits.Payers();
        return questions
            .Where(question => !question.Payments.Any(payment =>
                payment.Transaction.Amount > 0 && payers(payment.Transaction).Count > 0))
            .ToList();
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

    public IReadOnlyList<Approval> Approvals(IReadOnlyList<Question> questions)
    {
        var found = For(questions);
        var lines = budget.Lines();
        return questions
            .Select(question => (Question: question, Proposal: found.GetValueOrDefault(Questions.Key(question))))
            .Where(item => item.Proposal is not null && Ready(item.Proposal))
            .Select(item => Approval.Of(item.Question, item.Proposal!, lines, $"Proposed by {ModelName}"))
            .ToList();
    }
}
