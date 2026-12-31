namespace Pennywise.Core;

public sealed record ChooserLine(IReadOnlyList<long> Ids, string Name, IReadOnlyList<ChooserLine> Parts, bool ThroughJoint, string? Of = null);

public sealed record ChooserGroup(string Name, IReadOnlyList<ChooserLine> Lines);

public sealed record ChooserTab(string Owner, IReadOnlyList<ChooserGroup> Groups)
{
    public int Count => Groups.Sum(group => group.Lines.Count);
}

public static class LineChooser
{
    public static IReadOnlyList<ChooserTab> Tabs(IReadOnlyList<BudgetLine> lines, DateOnly date) => lines
        .Where(line => !(date >= line.StoppedFrom))
        .GroupBy(line => line.Owner)
        .Select(owner => (owner.Key, Lines: owner.ToList()))
        .Concat(lines.Any(line => line.Owner == BudgetView.Joint && !(date >= line.StoppedFrom))
            ? []
            : [(Key: BudgetView.Joint, Lines: new List<BudgetLine>())])
        .OrderBy(owner => owner.Key != BudgetView.Joint)
        .ThenBy(owner => owner.Key, StringComparer.Ordinal)
        .Select(owner => new ChooserTab(owner.Key, owner.Lines
            .GroupBy(line => line.Group)
            .Select(group => new ChooserGroup(group.Key, group
                .GroupBy(line => (line.Name, Gone: date == DateOnly.MinValue ? line.StoppedFrom : null))
                .Select(named => Line(named.Key.Name, named.ToList()))
                .ToList()))
            .ToList()))
        .ToList();

    public static string FirstTab(
        IReadOnlyList<string> payers, IReadOnlyList<long> earlier, IReadOnlyList<ChooserTab> tabs, IReadOnlyList<BudgetLine> lines)
    {
        var persons = tabs.Select(tab => tab.Owner).Where(owner => owner != BudgetView.Joint).ToHashSet();
        if (payers.Where(persons.Contains).Distinct().ToList() is [var payer])
            return payer;

        return lines.FirstOrDefault(line => earlier.Contains(line.Id) && persons.Contains(line.Owner))?.Owner ?? BudgetView.Joint;
    }

    private static ChooserLine Line(string name, IReadOnlyList<BudgetLine> named)
    {
        if (named is [var only])
        {
            var label = only.Part is null ? only.Name : $"{only.Name}, {only.Part}";
            return new ChooserLine([only.Id], label, [], only.ThroughJoint);
        }

        return new ChooserLine(named.Select(line => line.Id).ToList(), $"{name}, all {named.Count} parts",
            named.Select(line => new ChooserLine([line.Id], line.Part ?? LineNames.NoPart, [], line.ThroughJoint, name)).ToList(),
            named.All(line => line.ThroughJoint));
    }
}
