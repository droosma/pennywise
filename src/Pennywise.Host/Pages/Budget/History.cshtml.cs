using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed record TypedChange(string? Who, string? When, string? Note, bool Calculated);

public sealed record PartChange(AmountStep Step, TypedChange Typed);

public sealed record ShownChange(ChangedAmount Row, IReadOnlyList<PartChange> Parts);

public sealed record OtherChange(string When, string Who, string Subject, string What, string? Note);

public sealed record ComingYear(int Year, IReadOnlyList<ShownChange> Rows);

public sealed class HistoryModel(BudgetStore store, Users users, ReserveReader reserves, TimeProvider time) : PageModel
{
    public const string Biggest = "grootste";

    private IReadOnlyList<Change> _changes = [];

    public BudgetLine? Line { get; private set; }
    public string Owner { get; private set; } = BudgetView.Joint;
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public IReadOnlyList<int> Years { get; private set; } = [];
    public int Year { get; private set; }
    public bool BiggestFirst { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly? Started { get; private set; }
    public DateOnly? Since { get; private set; }
    public DateOnly? StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public decimal StartPerMonth { get; private set; }
    public decimal EndPerMonth { get; private set; }
    public decimal Difference { get; private set; }
    public decimal? CountedPerMonth { get; private set; }
    public IReadOnlyList<ShownChange> Rows { get; private set; } = [];
    public IReadOnlyList<ComingYear> Coming { get; private set; } = [];
    public IReadOnlyList<OtherChange> Others { get; private set; } = [];
    public List<string> Warnings { get; } = [];

    public void OnGet(string? van, string? jaar, string? volgorde, string? regel)
    {
        _changes = store.Changes();
        var lines = store.Lines();
        var incomes = store.Incomes();
        Today = BudgetForms.Today(time);
        Owners = BudgetView.Owners(lines, incomes, users.Persons());
        BiggestFirst = volgorde == Biggest;

        var unknownLine = false;
        if (!string.IsNullOrEmpty(regel))
        {
            if (long.TryParse(regel, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                && lines.SingleOrDefault(line => line.Id == id) is { } line)
                (Line, Owner) = (line, line.Owner);
            else
                unknownLine = true;
        }

        if (Line is null && !string.IsNullOrEmpty(van))
        {
            if (Owners.Contains(van))
                Owner = van;
            else
                Warnings.Add($"There is no budget of “{van}”. You see the joint budget.");
        }

        if (unknownLine)
        {
            var seen = Owner == BudgetView.Joint ? "the joint budget" : $"the budget of {Owner}";
            Warnings.Add($"There is no budget line “{regel}”. You see {seen}.");
        }

        Others = OtherChanges(lines);
        var budgetChanges = _changes.Where(change => change.Kind != ChangeKind.MonthStartSet).ToList();
        if (budgetChanges.Count == 0)
            return;

        var started = budgetChanges.Min(DayOf);
        Started = started;
        var addedThen = _changes
            .Where(change => change.Kind == ChangeKind.LineAdded && DayOf(change) == started)
            .Select(change => change.LineId!.Value)
            .ToHashSet();
        var shownLines = lines.Where(line => Line is null ? line.Owner == Owner : line.Id == Line.Id).ToList();
        var changes = BudgetChanges.Of(shownLines, started, addedThen);
        var rows = BudgetChanges.Rows(changes.Steps, step => Source(step)?.Note);
        var counted = rows.Where(row => row.Date <= Today).ToList();
        var coming = rows.Where(row => row.Date > Today).ToList();

        Years = counted.Select(row => row.Date.Year)
            .Concat(coming.Count > 0 ? [Today.Year] : [])
            .Distinct()
            .Order()
            .ToList();
        if (Years.Count == 0)
            return;

        Year = Years[^1];
        if (Line is null && !string.IsNullOrEmpty(jaar))
        {
            if (int.TryParse(jaar, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && Years.Contains(year))
                Year = year;
            else
                Warnings.Add($"There are no changes in “{jaar}”. You see {Year}.");
        }

        Rows = Shown(Line is null ? counted.Where(row => row.Date.Year == Year) : counted);
        if (Line is not null || Year == Today.Year)
        {
            Coming = coming.GroupBy(row => row.Date.Year)
                .OrderBy(year => year.Key)
                .Select(year => new ComingYear(year.Key, Shown(year)))
                .ToList();
        }

        if (Line is not null)
            return;

        var first = new DateOnly(Year, 1, 1);
        EndDate = Year < Today.Year ? new DateOnly(Year, 12, 31) : Today;
        var before = changes.PerYearBefore(first);
        var after = changes.PerYearOn(EndDate);
        StartPerMonth = before / 12;
        EndPerMonth = after / 12;
        Difference = (after - before) / 12;

        DateOnly? since = started.Year == Year && started > first ? started : null;
        var startDate = since ?? first.AddDays(-1);
        if (changes.PerYearOn(startDate) == before)
            (Since, StartDate) = (since, startDate);

        if (EndDate == Today)
        {
            var budget = BudgetView.Of(lines, incomes, Owner, Today, reserves.Read().Added(lines, Today)).All.Total.PerMonth;
            if (Dutch.Euro(budget) != Dutch.Euro(EndPerMonth))
                CountedPerMonth = budget;
        }
    }

    public string Address(string? owner = null, int? year = null, bool? biggest = null)
    {
        var address = $"/budget/geschiedenis?van={Uri.EscapeDataString(owner ?? Owner)}";
        if (owner is null)
            address += $"&jaar={year ?? Year}";
        return biggest ?? BiggestFirst ? $"{address}&volgorde={Biggest}" : address;
    }

    private IReadOnlyList<ShownChange> Shown(IEnumerable<ChangedAmount> rows)
    {
        var names = Names(users);
        return (BiggestFirst ? BudgetChanges.BiggestFirst(rows) : BudgetChanges.NewestFirst(rows))
            .Select(row => new ShownChange(row, row.Steps.Select(step => new PartChange(step, Typed(names, Source(step)))).ToList()))
            .ToList();
    }

    private TypedChange Typed(IReadOnlyDictionary<string, string> names, Change? change) => change is null
        ? new TypedChange(null, null, null, false)
        : new TypedChange(BudgetForms.Who(names, change), Day(change, time), change.Note, change.Calculated);

    private Change? Source(AmountStep step) => _changes.LastOrDefault(change =>
        change.LineId == step.Line.Id && !change.Undone && change.New?.From == step.Date
        && (step.Is is null
            ? change.Kind == ChangeKind.LineStopped
            : change.Kind is ChangeKind.LineAdded or ChangeKind.AmountChanged));

    private DateOnly DayOf(Change change) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(change.At, time.LocalTimeZone).DateTime);

    private IReadOnlyList<OtherChange> OtherChanges(IReadOnlyList<BudgetLine> lines)
    {
        if (_changes.Count == 0)
            return [];

        var started = _changes.Where(change => change.Kind != ChangeKind.MonthStartSet).Select(DayOf)
            .DefaultIfEmpty(DateOnly.MinValue).Min();
        var byId = lines.ToDictionary(line => line.Id);
        var shown = _changes.Where(change => change.Kind switch
        {
            ChangeKind.LineRenamed or ChangeKind.LineCorrected => Line is null
                ? byId[change.LineId!.Value].Owner == Owner || change.Old?.Owner == Owner || change.New?.Owner == Owner
                : change.LineId == Line.Id,
            ChangeKind.IncomeAdded => Line is null && (Owner == BudgetView.Joint || change.New!.Owner == Owner)
                && !(DayOf(change) == started && change.New!.From is null),
            ChangeKind.MonthStartSet => Line is null,
            _ => false,
        }).OrderByDescending(change => change.Id).ToList();

        return BudgetForms.History(shown, users, time)
            .Zip(shown, (entry, change) => new OtherChange(entry.When, entry.Who,
                change.LineId is { } id ? Named(byId[id])
                    : change.Kind == ChangeKind.MonthStartSet ? "Household" : "Income", entry.What, entry.Note))
            .ToList();
    }
}
