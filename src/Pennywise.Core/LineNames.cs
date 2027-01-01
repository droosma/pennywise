namespace Pennywise.Core;

public sealed record LinePlace(string Group, string Name, BudgetLine? Taken);

public static class LineNames
{
    public const string NoPart = "Other";

    public static LinePlace Place(IReadOnlyList<BudgetLine> others, IReadOnlyList<BudgetLine> placed, DateOnly today,
        bool wholeName = false, DateOnly? since = null, BudgetLine? stored = null)
    {
        var (owner, group, name) = (placed[0].Owner, placed[0].Group.Trim(), placed[0].Name.Trim());
        var inGroup = others.Where(line => line.Owner == owner && Same(line.Group, group))
            .OrderByDescending(line => Runs(line, today))
            .ToList();
        var named = inGroup.Where(line => Same(line.Name, name)).ToList();
        var own = stored is not null && stored.Owner == owner && Runs(stored, today) ? stored : null;
        var groupStays = own?.Group == group && !inGroup.Any(line => Runs(line, today));
        var nameStays = (own?.Group, own?.Name) == (group, name) && !named.Any(line => Runs(line, today));

        return new LinePlace(
            groupStays ? group : inGroup.FirstOrDefault()?.Group ?? group,
            nameStays ? name : named.FirstOrDefault()?.Name ?? name,
            named.FirstOrDefault(other => placed.Any(line =>
                (wholeName || Same(line.Part ?? NoPart, other.Part ?? NoPart)) && Together(line, other, since))));
    }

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

    private static bool Runs(BudgetLine line, DateOnly today) =>
        line.StoppedFrom is not { } stop || (stop > today && !(stop <= line.Start));

    private static bool Together(BudgetLine one, BudgetLine other, DateOnly? since)
    {
        var from = new[] { one.Start, other.Start, since }.Max() ?? DateOnly.MinValue;
        var stop = new[] { one.StoppedFrom, other.StoppedFrom }.Min() ?? DateOnly.MaxValue;
        return from < stop;
    }

    private static bool Same(string one, string other) => one.Trim().Equals(other.Trim(), StringComparison.OrdinalIgnoreCase);
}
