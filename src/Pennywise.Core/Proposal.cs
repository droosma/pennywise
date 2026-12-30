namespace Pennywise.Core;

public enum ProposalKind { Lines, Outside, Unknown }

public sealed record Proposal(ProposalKind Kind, IReadOnlyList<long> LineIds, int Chance, string Reason);

public sealed record PaymentGroup(
    string Holder,
    bool MoneyIn,
    string Method,
    int Count,
    IReadOnlyList<decimal> Amounts,
    IReadOnlyList<int> Months,
    IReadOnlyList<string> Descriptions,
    string? CreditorId);

public sealed record PlacedExample(PaymentGroup Group, ProposalKind Kind, IReadOnlyList<long> LineIds);
