using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public abstract record ProposalOutcome(string Id)
{
    public sealed record Yes(string Id, IReadOnlyList<Payment> AsSaved, MadeRule? Rule) : ProposalOutcome(Id);

    public sealed record No(string Id) : ProposalOutcome(Id);

    public sealed record Else(string Id) : ProposalOutcome(Id);

    public sealed record Divided(string Id, IReadOnlyList<string> Lines) : ProposalOutcome(Id);
}

public sealed class ProposalItem(string key, Approval shown)
{
    public string Key => key;

    public Approval Shown { get; set; } = shown;

    public ProposalOutcome? Outcome { get; set; }
}

public sealed class ProposalVisit(IReadOnlyList<ProposalItem> items)
{
    public IReadOnlyList<ProposalItem> Items => items;

    public (string Key, string Message)? Refused { get; set; }

    public string? LastDivided { get; set; }
}

public sealed class ProposalVisits : Kept<ProposalVisit>;
