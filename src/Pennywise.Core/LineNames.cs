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
            && Counts(line, from));

    public static IReadOnlyList<BudgetLine> Whole(IReadOnlyList<BudgetLine> lines, BudgetLine line) =>
        lines.Where(other => (other.Owner, other.Group, other.Name) == (line.Owner, line.Group, line.Name))
            .OrderByDescending(other => other.Id == line.Id)
            .ToList();

    public static IReadOnlyList<string> Groups(IReadOnlyList<BudgetLine> lines, string owner, DateOnly since) =>
        lines.Where(line => line.Owner == owner && !(line.StoppedFrom <= since))
            .Select(line => line.Group)
            .Distinct()
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static string SpelledGroup(IEnumerable<BudgetLine> others, string owner, string group) =>
        others.FirstOrDefault(line => line.Owner == owner && Same(line.Group, group))?.Group ?? group;

    public static bool Holds(IEnumerable<BudgetLine> others, string owner, string group, string name, DateOnly from) =>
        others.Any(line => line.Owner == owner && Same(line.Group, group) && Same(line.Name, name) && Counts(line, from));

    private static bool Counts(BudgetLine line, DateOnly from) =>
        line.StoppedFrom is not { } stop || (stop > from && !(stop <= line.Start));

    private static bool Same(string one, string other) => one.Equals(other, StringComparison.OrdinalIgnoreCase);
}
