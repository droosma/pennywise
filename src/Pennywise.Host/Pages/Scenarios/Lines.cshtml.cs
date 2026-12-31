using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Scenarios;

public sealed class CutRow
{
    public long Line { get; set; }
    public string? Kind { get; set; }
    public string? Amount { get; set; }
    public string? From { get; set; }
}

public sealed record Monthly(decimal Now, decimal Then, decimal Difference)
{
    public static Monthly Of(decimal now, decimal then) => new(now, then, then - now);

    public static Monthly Sum(IEnumerable<ScenarioLine> lines)
    {
        var list = lines.ToList();
        return Of(list.Sum(line => line.Now), list.Sum(line => line.Then));
    }

    public RowSum Sum(IReadOnlyList<Monthly> parts) => new(parts.Count,
    [
        Cents(Now) - parts.Sum(part => Cents(part.Now)),
        Cents(Then) - parts.Sum(part => Cents(part.Then)),
        Cents(Difference) - parts.Sum(part => Cents(part.Difference)),
    ]);

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}

public sealed record ChoiceLine(int Index, long Id, string Name, string How, Monthly Total, CutRow Row);

public sealed record ChoiceGroup(string Key, string Name, Monthly Total, IReadOnlyList<ChoiceLine> Lines);

public sealed record ChoiceOwner(string Owner, IReadOnlyList<ChoiceGroup> Groups);

[ExpiredForm]
[RequestFormLimits(ValueCountLimit = 20_000)]
public sealed class LinesModel(ScenarioStore store, BudgetStore budget, SavedNotices notices) : PageModel
{
    public long Id { get; private set; }
    public string Title { get; private set; } = "";
    public DateOnly Start { get; private set; }
    public DateOnly Month { get; private set; }
    public Monthly Total { get; private set; } = Monthly.Of(0m, 0m);
    public IReadOnlyList<ChoiceOwner> Owners { get; private set; } = [];
    public IEnumerable<RowSum> Sums => Owners.SelectMany(owner => owner.Groups)
        .Select(group => group.Total.Sum(group.Lines.Select(line => line.Total).ToList()))
        .Append(Total.Sum(Owners.SelectMany(owner => owner.Groups).Select(group => group.Total).ToList()));
    public Dictionary<string, string> Errors { get; } = [];
    public HashSet<string> OpenGroups { get; } = [];
    public Notice? Notice { get; private set; }
    public bool Unsaved { get; private set; }

    public IActionResult OnGet(long id, string? melding, string? fout, string[] open)
    {
        if (Find(id) is not { } scenario)
            return Gone();

        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        OpenGroups.UnionWith(open);
        var lines = Listed(scenario);
        Show(scenario, lines, lines.Select(line => Stored(scenario, line)).ToList(), scenario.Cuts);
        return Page();
    }

    public IActionResult OnPost(long id, List<CutRow> rows, string[] open, long? group)
    {
        if (Find(id) is not { } scenario)
            return Gone();

        var lines = Listed(scenario);
        var posted = new Dictionary<long, CutRow>();
        foreach (var row in rows)
        {
            if (!Enum.TryParse<CutKind>(row.Kind, out var kind) || !Enum.IsDefined(kind) || !posted.TryAdd(row.Line, row))
                return BadRequest();
        }

        var form = lines.Select(line => posted.GetValueOrDefault(line.Id) ?? Stored(scenario, line)).ToList();
        OpenGroups.UnionWith(open);
        if (group is not null)
        {
            if (lines.FirstOrDefault(line => line.Id == group) is not { } chosen)
                return BadRequest();

            foreach (var (line, row) in lines.Zip(form))
            {
                if ((line.Owner, line.Group) == (chosen.Owner, chosen.Group))
                    (row.Kind, row.Amount) = (nameof(CutKind.Stops), null);
            }

            OpenGroups.Add(Key(chosen));
        }

        var cuts = scenario.Cuts.ToDictionary(cut => cut.LineId);
        var sent = new List<Cut>();
        foreach (var (line, row) in lines.Zip(form))
        {
            var errors = new Dictionary<string, string>();
            var cut = Read(scenario, row, cuts.GetValueOrDefault(line.Id), errors);
            foreach (var (field, message) in errors)
                Errors[$"{line.Id}.{field}"] = message;
            if (errors.Count > 0)
            {
                OpenGroups.Add(Key(line));
                continue;
            }

            cuts[line.Id] = cut;
            if (posted.ContainsKey(line.Id))
                sent.Add(cut);
        }

        if (group is null && Errors.Count == 0)
        {
            var kept = scenario.Cuts.Where(cut => sent.All(other => other.LineId != cut.LineId));
            var changed = scenario with { Cuts = kept.Concat(sent).ToList() };
            try
            {
                store.Save(changed, CurrentUser.From(User)!.Id);
            }
            catch (InvalidOperationException)
            {
                return Gone();
            }

            Show(changed, lines, form, changed.Cuts);
            var message = new Notice([$"Saved. Per month in {Dutch.MonthYear(Month)}:"])
            {
                Rows = new NoticeRows(
                [
                    new NoticeRow("In the scenario", [Dutch.Euro(Total.Then)]),
                    new NoticeRow("Now", [Dutch.Euro(Total.Now)]),
                ]),
            };
            var query = string.Concat(OpenGroups.Select(key => $"&open={Uri.EscapeDataString(key)}"));
            return Redirect($"/scenarios/{id}/kosten?melding={notices.Add(message)}{query}");
        }

        if (group is not null)
            Errors.Clear();
        Unsaved = true;
        Show(scenario, lines, form, cuts.Values.ToList());
        return Page();
    }

    private static Cut Read(Scenario scenario, CutRow row, Cut? stored, IDictionary<string, string> errors)
    {
        var kind = Enum.Parse<CutKind>(row.Kind!);
        decimal? perMonth = null;
        if (kind == CutKind.Cheaper)
            perMonth = Amount(row.Amount, errors);
        else if (Clean(row.Amount) is { } typed && (stored?.PerMonth is not { } before || typed != Input(before)))
            errors["Amount"] = "Choose “Can be cheaper” to use this amount, or empty the field.";

        var from = ScenarioForm.Month(row.From, "From", errors);
        if (!errors.ContainsKey("From") && from < FirstDay(scenario.Start))
            errors["From"] = $"The scenario starts in {Dutch.MonthYear(scenario.Start)}. Choose that month or a later one.";

        return new Cut(row.Line, kind, perMonth, from);
    }

    private static CutRow Stored(Scenario scenario, BudgetLine line)
    {
        var cut = scenario.Cuts.FirstOrDefault(other => other.LineId == line.Id);
        var from = cut is null || cut.From < scenario.Start ? scenario.Start : cut.From;
        return new CutRow
        {
            Line = line.Id,
            Kind = (cut?.Kind ?? ScenarioCosts.Default(line)).ToString(),
            Amount = cut?.PerMonth is { } perMonth ? Input(perMonth) : null,
            From = ScenarioForm.InputMonth(from),
        };
    }

    private IReadOnlyList<BudgetLine> Listed(Scenario scenario)
    {
        var lastDay = LastDay(scenario.Start);
        return budget.Lines().Where(line => line.StoppedFrom is not { } stop || stop > lastDay).ToList();
    }

    private void Show(Scenario scenario, IReadOnlyList<BudgetLine> lines, IReadOnlyList<CutRow> form, IReadOnlyList<Cut> cuts)
    {
        Id = scenario.Id;
        Title = scenario.Name;
        Start = FirstDay(scenario.Start);
        var listed = lines.Select(line => line.Id).ToHashSet();
        Month = cuts.Where(cut => cut.Kind != CutKind.MustStay && listed.Contains(cut.LineId))
            .Select(cut => FirstDay(cut.From))
            .Append(Start)
            .Max();

        var costs = ScenarioCosts.In(Month, lines, cuts);
        var saved = scenario.Cuts.Select(cut => cut.LineId).ToHashSet();
        var shown = costs.Select((cost, index) => (Cost: cost, View: new ChoiceLine(index, cost.Line.Id, BudgetForms.Named(cost.Line),
            How(cost.Line, saved.Count > 0 && !saved.Contains(cost.Line.Id)), Monthly.Of(cost.Now, cost.Then), form[index]))).ToList();

        Total = Monthly.Sum(costs);
        Owners = BudgetView.Owners(lines, [])
            .Select(owner => new ChoiceOwner(owner, shown
                .Where(line => line.Cost.Line.Owner == owner)
                .GroupBy(line => line.Cost.Line.Group)
                .Select(group => new ChoiceGroup(Key(group.First().Cost.Line), group.Key,
                    Monthly.Sum(group.Select(line => line.Cost)), group.Select(line => line.View).ToList()))
                .OrderByDescending(group => group.Total.Now)
                .ToList()))
            .Where(owner => owner.Groups.Count > 0)
            .ToList();
    }

    private string How(BudgetLine line, bool added)
    {
        var lastDay = LastDay(Month);
        var version = line.IgnoringStop(lastDay) ?? line.Versions.OrderBy(other => other.From).First();
        var parts = new List<string>();
        if (version.Rhythm != Rhythm.Monthly)
            parts.Add($"{Dutch.Euro(BudgetLine.PerYear(line.Kind, version))} per year");
        if (line.Kind != LineKind.Bill)
            parts.Add(Budget.LineModel.KindLabel(line.Kind).ToLowerInvariant());
        if (line.Start is { } start && start > lastDay)
            parts.Add($"starts {Dutch.Date(start)}");
        if (line.StoppedFrom is { } stop)
            parts.Add($"stops {Dutch.Date(stop)}");
        if (added)
            parts.Add("new");

        return string.Join(" · ", parts);
    }

    private static string Key(BudgetLine line) => $"{line.Owner}/{line.Group}";

    private static DateOnly FirstDay(DateOnly date) => new(date.Year, date.Month, 1);

    private static DateOnly LastDay(DateOnly date) => FirstDay(date).AddMonths(1).AddDays(-1);

    private Scenario? Find(long id) => store.All().FirstOrDefault(scenario => scenario.Id == id);

    private RedirectResult Gone() => Redirect($"/scenarios?melding={notices.Add(Notice.Refused([IndexModel.Gone]))}");
}
