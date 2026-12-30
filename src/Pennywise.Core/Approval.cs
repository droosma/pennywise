using System.Security.Cryptography;
using System.Text.Json;

namespace Pennywise.Core;

public sealed record Approval(
    Question Question, Proposal Proposal, IReadOnlyList<(long Id, Placement Placement)> Placements, Rule? Rule)
{
    public IReadOnlyList<(long LineId, decimal Amount)> Split =>
        Placements
            .Select(placement => placement.Placement)
            .OfType<Placement.OnLines>()
            .SelectMany(placement => placement.Parts)
            .GroupBy(part => part.LineId)
            .Select(line => (line.Key, line.Sum(part => part.Amount)))
            .ToList();

    public string Stamp => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Key = Questions.Key(Question),
        Parts = Placements.Select(placement => placement.Placement switch
        {
            Placement.OnLines lines =>
                $"{placement.Id}:{string.Join(';', lines.Parts.Select(part => FormattableString.Invariant($"{part.LineId}={part.Amount}")))}",
            Placement.Outside outside => $"{placement.Id}:outside:{outside.Reason}",
            _ => throw new InvalidOperationException("A proposal places a payment on lines or outside the budget."),
        }),
    })));

    public static bool Fits(Proposal proposal, Question question, IReadOnlyList<BudgetLine> lines, DateOnly today) =>
        proposal.Kind switch
        {
            ProposalKind.Outside => true,
            ProposalKind.Lines => proposal.LineIds.Count > 0 && proposal.LineIds.All(id =>
                lines.FirstOrDefault(line => line.Id == id) is { } line
                && !(today >= line.StoppedFrom)
                && !(question.Payments.Max(payment => payment.Transaction.Date) >= line.StoppedFrom)),
            _ => false,
        };

    public static Approval Of(Question question, Proposal proposal, IReadOnlyList<BudgetLine> lines, string noReason)
    {
        RuleTarget target;
        Func<BankTransaction, Placement> place;
        if (proposal.Kind == ProposalKind.Lines)
        {
            var chosen = lines.Where(line => proposal.LineIds.Contains(line.Id)).ToList();
            target = new RuleTarget.Lines(chosen.Select(line => line.Id).ToList());
            place = payment => new Placement.OnLines(Core.Split.ByBudget(payment.Amount, chosen, payment.Date));
        }
        else
        {
            var reason = string.IsNullOrWhiteSpace(proposal.Reason) ? noReason : proposal.Reason;
            target = new RuleTarget.Outside(reason);
            place = _ => new Placement.Outside(reason);
        }

        var once = question.Payments.Count == 1 && target is RuleTarget.Outside;
        return new Approval(question, proposal,
            question.Payments.Select(payment => (payment.Id, place(payment.Transaction))).ToList(),
            !once && question.Conditions is { } conditions ? conditions with { Target = target } : null);
    }
}
