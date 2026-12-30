namespace Pennywise.Core;

public enum CutKind { MustStay, Cheaper, Stops }

public sealed record Cut(long LineId, CutKind Kind, decimal? PerMonth, DateOnly From);

public sealed record ScenarioLine(BudgetLine Line, CutKind Kind, decimal Now, decimal Then);

public static class ScenarioCosts
{
    public static CutKind Default(BudgetLine line) => line.Kind == LineKind.Saving ? CutKind.Stops : CutKind.MustStay;

    public static IReadOnlyList<ScenarioLine> In(DateOnly month, IReadOnlyList<BudgetLine> lines, IReadOnlyList<Cut> cuts)
    {
        var lastDay = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        var cutPerLine = cuts.ToDictionary(cut => cut.LineId);
        return lines.Select(line => Line(line, cutPerLine.GetValueOrDefault(line.Id), lastDay)).ToList();
    }

    private static ScenarioLine Line(BudgetLine line, Cut? cut, DateOnly lastDay)
    {
        var kind = cut?.Kind ?? Default(line);
        var now = line.PerMonth(lastDay);
        var started = cut is null || cut.From <= lastDay;
        var then = (started ? kind : CutKind.MustStay) switch
        {
            CutKind.Stops => 0m,
            CutKind.Cheaper when line.On(lastDay) is not null =>
                line.Kind == LineKind.Refund ? -cut!.PerMonth!.Value : cut!.PerMonth!.Value,
            _ => now,
        };
        return new ScenarioLine(line, kind, now, then);
    }
}
