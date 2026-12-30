namespace Pennywise.Core;

public abstract record Placement
{
    private Placement()
    {
    }

    public sealed record OnLines(IReadOnlyList<(long LineId, decimal Amount)> Parts) : Placement;

    public sealed record Transfer(long OtherAccountId) : Placement;

    public sealed record Outside(string Reason) : Placement;

    public sealed record Settled(long GroupId, decimal Difference) : Placement;
}
