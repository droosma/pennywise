namespace Pennywise.Core;

public abstract record Placement
{
    private Placement()
    {
    }

    public sealed record OnLines(IReadOnlyList<(long LineId, decimal Amount)> Parts, decimal Unknown = 0m) : Placement;

    public sealed record Transfer(long OtherAccountId) : Placement;

    public sealed record Outside(string Reason) : Placement;

    public sealed record Settled(long GroupId) : Placement;

    public sealed record Deposit(string Person, DateOnly Month) : Placement;
}
