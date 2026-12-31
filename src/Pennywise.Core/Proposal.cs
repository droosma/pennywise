namespace Pennywise.Core;

public enum ProposalKind { Lines, Outside, Unknown }

public sealed record Proposal(ProposalKind Kind, IReadOnlyList<long> LineIds, int Chance, string Reason);

public sealed record StoredProposal(
    Proposal Proposal, string Model, long Budget, string Language, bool Declined = false)
{
    public bool StillStands(string model, string language, long budget, int limit) =>
        Model == model
        && (Declined || Language == language
            && (Budget == budget || Proposal.Kind != ProposalKind.Unknown && Proposal.Chance >= limit));
}

public sealed record PaymentGroup(
    string Holder,
    bool MoneyIn,
    string Method,
    int Count,
    IReadOnlyList<decimal> Amounts,
    IReadOnlyList<int> Months,
    IReadOnlyList<string> Descriptions,
    string? CreditorId);

public sealed record PlacedExample(
    PaymentGroup Group, ProposalKind Kind, IReadOnlyList<long> LineIds, string BankName = "");
