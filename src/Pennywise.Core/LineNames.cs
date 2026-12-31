namespace Pennywise.Core;

public static class LineNames
{
    public const string NoPart = "Other";

    public static (string Group, string Name) Spelled(
        IReadOnlyList<BudgetLine> lines, string owner, string group, string name)
    {
        var inGroup = lines.Where(line => line.Owner == owner && Same(line.Group, group)).ToList();
        return (inGroup.FirstOrDefault()?.Group ?? group,
            inGroup.FirstOrDefault(line => Same(line.Name, name))?.Name ?? name);
    }

    public static BudgetLine? Taken(
        IReadOnlyList<BudgetLine> lines, string owner, string group, string name, string? part, DateOnly from) =>
        lines.FirstOrDefault(line => line.Owner == owner && Same(line.Group, group) && Same(line.Name, name)
            && Same(line.Part ?? NoPart, part ?? NoPart)
            && (line.StoppedFrom is not { } stop || (stop > from && !(stop <= line.Start))));

    private static bool Same(string one, string other) => one.Equals(other, StringComparison.OrdinalIgnoreCase);
}
