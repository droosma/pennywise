namespace Pennywise.Core;

public sealed record AmountStep(BudgetLine Line, DateOnly Date, AmountVersion? Was, AmountVersion? Is)
{
    public decimal PerYear => Yearly(Line, Is) - Yearly(Line, Was);

    internal static decimal Yearly(BudgetLine line, AmountVersion? version) =>
        version is null ? 0m : BudgetLine.PerYear(line.Kind, version);
}

public sealed record ChangedAmount(DateOnly Date, IReadOnlyList<AmountStep> Steps)
{
    public BudgetLine Line => Steps[0].Line;

    public decimal PerYear => Steps.Sum(step => step.PerYear);

    public decimal PerMonth => PerYear / 12;

    public AmountVersion? Was => Together(step => step.Was);

    public AmountVersion? Is => Together(step => step.Is);

    private AmountVersion? Together(Func<AmountStep, AmountVersion?> amount)
    {
        var known = Steps
            .Select(step => (step.Line.Kind, Version: amount(step)))
            .Where(part => part.Version is not null)
            .Select(part => (part.Kind, Version: part.Version!))
            .ToList();
        if (known.Count < 2)
        {
            return known.SingleOrDefault().Version;
        }

        var sign = Steps.All(step => step.Line.Kind == LineKind.Refund) ? -1 : 1;
        return known.Select(part => part.Version.Rhythm).Distinct().Count() == 1
            ? known[0].Version with
            {
                Amount = sign * known.Sum(part => part.Kind == LineKind.Refund ? -part.Version.Amount : part.Version.Amount),
            }
            : new AmountVersion(sign * known.Sum(part => BudgetLine.PerYear(part.Kind, part.Version)), Rhythm.Yearly, null);
    }
}

public sealed record BudgetChanges(IReadOnlyList<AmountStep> Steps, decimal StartPerYear)
{
    public static BudgetChanges Of(IReadOnlyList<BudgetLine> lines, DateOnly firstDay, IReadOnlySet<long> addedOnFirstDay)
    {
        var steps = new List<AmountStep>();
        var start = 0m;
        foreach (var line in lines)
        {
            var dates = line.Versions.Select(version => version.From)
                .Append(line.StoppedFrom)
                .OfType<DateOnly>()
                .Distinct()
                .Order()
                .ToList();
            var first = line.Versions.Min(version => version.From ?? DateOnly.MinValue);
            var fromStart = first == DateOnly.MinValue || (first <= firstDay && addedOnFirstDay.Contains(line.Id));
            var amount = fromStart ? line.IgnoringStop(first) : null;
            start += AmountStep.Yearly(line, amount);

            foreach (var date in dates)
            {
                var next = line.On(date);
                if ((amount?.Amount, amount?.Rhythm) != (next?.Amount, next?.Rhythm))
                {
                    steps.Add(new AmountStep(line, date, amount, next));
                }

                amount = next;
            }
        }

        return new BudgetChanges(steps, start);
    }

    public decimal PerYearBefore(DateOnly date) => StartPerYear + Steps.Where(step => step.Date < date).Sum(step => step.PerYear);

    public decimal PerYearOn(DateOnly date) => StartPerYear + Steps.Where(step => step.Date <= date).Sum(step => step.PerYear);

    public static IReadOnlyList<ChangedAmount> Rows(IEnumerable<AmountStep> steps, Func<AmountStep, string?> reason) => steps
        .GroupBy(step => (step.Date, step.Line.Owner, step.Line.Group, step.Line.Name,
            Single: step.Line.Part is null ? step.Line.Id : 0, New: step.Was is null, Stopped: step.Is is null,
            Reason: reason(step)))
        .Select(same => new ChangedAmount(same.Key.Date,
            same.OrderBy(step => step.Line.Part, StringComparer.Ordinal).ThenBy(step => step.Line.Id).ToList()))
        .ToList();

    public static IReadOnlyList<ChangedAmount> NewestFirst(IEnumerable<ChangedAmount> rows) => rows
        .OrderByDescending(row => row.Date)
        .ThenByDescending(row => Math.Abs(row.PerYear))
        .ThenBy(row => row.Line.Name, StringComparer.Ordinal)
        .ToList();

    public static IReadOnlyList<ChangedAmount> BiggestFirst(IEnumerable<ChangedAmount> rows) => rows
        .OrderByDescending(row => Math.Abs(row.PerYear))
        .ThenByDescending(row => row.Date)
        .ThenBy(row => row.Line.Name, StringComparer.Ordinal)
        .ToList();
}
