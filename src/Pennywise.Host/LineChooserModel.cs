using Pennywise.Core;
using Pennywise.Host.Pages.Transactions;

namespace Pennywise.Host;

public sealed record LineChooserModel(
    IReadOnlyList<ChooserTab> Tabs, Func<string, string> OwnerLabel, string Open, string Field, IReadOnlySet<long> Chosen)
{
    public const string NotInBudget = "out";

    public bool Multi { get; init; }

    public bool Focus { get; init; }

    public bool AllUsed { get; init; }

    public string Id { get; init; } = "tab";

    public (AnswerPageModel Page, Card Card)? Answer { get; init; }

    public IReadOnlyList<(string Owner, string Group, ChooserLine Line)> ThroughJoint { get; init; } = [];

    public static IReadOnlyList<(string Owner, string Group, ChooserLine Line)> PaidThroughJoint(IReadOnlyList<ChooserTab> tabs) => tabs
        .Where(tab => tab.Owner != BudgetView.Joint)
        .SelectMany(tab => tab.Groups.SelectMany(group => group.Lines
            .Where(line => line.ThroughJoint)
            .Select(line => (tab.Owner, group.Name, line))))
        .ToList();
}

public static class LineChooserField
{
    public static List<long> Ids(string? text) => (text ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(id => long.TryParse(id, out var line) ? line : 0)
        .ToList();
}
