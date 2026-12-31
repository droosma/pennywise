namespace Pennywise.Core;

public enum CalcChangeKind { Added, Removed, Price, Usage }

public sealed record CalcChange(string Block, string Name, CalcChangeKind Kind, decimal? Before, decimal? After, string? Unit);

public static class CalculationChanges
{
    public static IReadOnlyList<CalcChange> Between(Calculation older, Calculation newer)
    {
        var changes = new List<CalcChange>();
        foreach (var (name, after) in newer.Shared)
        {
            if (older.Shared.TryGetValue(name, out var before) && before != after)
            {
                changes.Add(new CalcChange("", name, CalcChangeKind.Usage, before, after, null));
            }
        }

        var left = older.Rows.ToList();
        foreach (var row in newer.Rows)
        {
            var index = left.FindIndex(other => (other.Block, other.Name, other.Kind) == (row.Block, row.Name, row.Kind));
            if (index < 0)
            {
                changes.Add(new CalcChange(row.Block, row.Name, CalcChangeKind.Added, null, null, null));
                continue;
            }

            var old = left[index];
            left.RemoveAt(index);
            if (old.Price != row.Price)
            {
                changes.Add(new CalcChange(row.Block, row.Name, CalcChangeKind.Price, old.Price, row.Price, row.Unit));
            }

            if (old.Quantity != row.Quantity)
            {
                changes.Add(new CalcChange(row.Block, row.Name, CalcChangeKind.Usage, old.Quantity, row.Quantity, row.Unit));
            }

            if (old.PerUnit != row.PerUnit)
            {
                changes.Add(new CalcChange(row.Block, row.Name, CalcChangeKind.Usage, old.PerUnit, row.PerUnit, null));
            }
        }

        changes.AddRange(left.Select(row => new CalcChange(row.Block, row.Name, CalcChangeKind.Removed, null, null, null)));
        return changes;
    }
}
