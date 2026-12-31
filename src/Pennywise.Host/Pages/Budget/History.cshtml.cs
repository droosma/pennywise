using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed record ChangeRow(long Id, string Subject, string Url, string When, string Who, string What,
    string? Old, string? New, string? From, string? PerYear, string? Note);

public sealed class HistoryModel(BudgetStore store, Users users, TimeProvider time) : PageModel
{
    public const int PageSize = 50;

    private const string None = "none";

    public BudgetLine? Line { get; private set; }
    public IReadOnlyList<ChangeRow> Rows { get; private set; } = [];
    public int Total { get; private set; }
    public int Number { get; private set; }
    public int Pages { get; private set; }
    public List<string> Warnings { get; } = [];

    public void OnGet(string? regel, string? pagina)
    {
        var changes = store.Changes();
        var lines = store.Lines().ToDictionary(line => line.Id);

        if (!string.IsNullOrEmpty(regel))
        {
            if (long.TryParse(regel, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && lines.TryGetValue(id, out var line))
                Line = line;
            else
                Warnings.Add($"There is no budget line “{regel}”. You see all changes.");
        }

        var shown = changes
            .Where(change => Line is null || change.LineId == Line.Id)
            .OrderByDescending(change => change.Id)
            .ToList();
        Total = shown.Count;
        Pages = Math.Max(1, (Total + PageSize - 1) / PageSize);
        Number = 1;

        if (!string.IsNullOrEmpty(pagina))
        {
            if (int.TryParse(pagina, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= Pages)
                Number = number;
            else
                Warnings.Add($"There is no page “{pagina}”. You see the newest changes.");
        }

        var names = Names(users);
        var earlier = changes.ToLookup(change => change.LineId);
        Rows = shown
            .Skip((Number - 1) * PageSize)
            .Take(PageSize)
            .Select(change => Row(change, names, lines, earlier))
            .ToList();
    }

    private ChangeRow Row(Change change, IReadOnlyDictionary<string, string> names,
        Dictionary<long, BudgetLine> lines, ILookup<long?, Change> earlier)
    {
        var (old, now) = (change.Old, change.New!);
        var line = change.LineId is { } id ? lines[id] : null;
        var row = new ChangeRow(change.Id,
            line is null
                ? $"Income of {now.Owner}"
                : $"{Title(new ChangeValue(Group: line.Group, Name: line.Name, Part: line.Part))} ({IndexModel.Label(line.Owner)})",
            line is null ? "/budget/inkomen" : $"/budget/geschiedenis?regel={line.Id}",
            Day(change, time), Who(names, change), "", null, null,
            now.From is { } from ? Dutch.Date(from) : null, null, change.Note);

        switch (change.Kind)
        {
            case ChangeKind.LineAdded:
                return row with
                {
                    What = "line added",
                    Old = None,
                    New = Money(now),
                    From = row.From ?? "the start",
                    PerYear = Difference(null, BudgetLine.PerYear(line!.Kind, Version(now))),
                };
            case ChangeKind.AmountChanged:
                return row with
                {
                    What = change.Calculated ? "calculated" : "amount changed",
                    Old = old is null ? None : Money(old),
                    New = Money(now),
                    PerYear = Difference(old is null ? null : BudgetLine.PerYear(line!.Kind, Version(old)),
                        BudgetLine.PerYear(line!.Kind, Version(now))),
                };
            case ChangeKind.LineStopped when old is null:
                var stopped = AmountBefore(line!, earlier[change.LineId], change.Id, now.From!.Value);
                return row with
                {
                    What = "line stopped",
                    Old = stopped is null ? None : $"{Dutch.Euro(stopped.Amount)} {Dutch.Rhythm(stopped.Rhythm)}",
                    New = None,
                    PerYear = stopped is null ? null : Difference(BudgetLine.PerYear(line!.Kind, stopped), 0m),
                };
            case ChangeKind.LineStopped:
                return row with { What = $"stop date moved, was {Dutch.Date(old.From!.Value)}" };
            case ChangeKind.LineKept:
                return row with { What = $"stop taken back, was {Dutch.Date(old!.From!.Value)}" };
            case ChangeKind.LineRenamed:
                return row with { What = $"name changed from {Title(old!)} to {Title(now)}" };
            case ChangeKind.LineCorrected:
                return row with { What = $"corrected. {Correction(old!, now)}" };
            case ChangeKind.IncomeAdded:
                return row with
                {
                    What = "income entered",
                    Old = old is null ? None : $"{Dutch.Euro(old.Amount!.Value)} per month",
                    New = $"{Dutch.Euro(now.Amount!.Value)} per month",
                    From = row.From ?? "the start",
                    PerYear = Difference(old?.Amount * 12, now.Amount!.Value * 12),
                };
            default:
                return row with { What = change.Kind.ToString() };
        }
    }

    private static AmountVersion? AmountBefore(BudgetLine line, IEnumerable<Change> changes, long before, DateOnly date)
    {
        var versions = changes
            .Where(change => change.Id < before && !change.Undone && change.Kind is ChangeKind.LineAdded or ChangeKind.AmountChanged)
            .Select(change => Version(change.New!))
            .ToList();
        return (line with { Versions = versions, StoppedFrom = null }).On(date);
    }

    private static AmountVersion Version(ChangeValue value) => new(value.Amount!.Value, value.Rhythm!.Value, value.From);

    private static string Difference(decimal? before, decimal after)
    {
        var change = YearlyChange.Between(before, after);
        var euro = Dutch.Change(change.Amount);
        return change.Fraction is { } fraction ? $"{euro} ({Dutch.PercentChange(fraction)})" : euro;
    }
}
