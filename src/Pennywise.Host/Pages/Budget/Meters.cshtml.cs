using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed class ReadingForm
{
    public long Meter { get; set; }
    public string? Value { get; set; }
    public string? Date { get; set; }
    public string? Answer { get; set; }
}

public sealed class LinkInput
{
    public long Line { get; set; }
    public string? Block { get; set; }
    public string? Row { get; set; }
    public long? Meter { get; set; }
    public long? Minus { get; set; }
}

public sealed record UsageRow(BudgetLine Line, string Block, string Name, string? Unit, MeterLink? Link)
{
    public long? Meter { get; init; } = Link?.MeterId;

    public long? Minus { get; init; } = Link?.MinusMeterId;
}

public sealed record ShownReading(long Id, Reading Reading, bool Replaced);

public sealed record YearCost(string Line, long LineId, decimal PerYear);

public sealed record ShownMeter(Meter Meter, string Usage, Reading? Last, IReadOnlyList<ShownReading> Readings)
{
    public IReadOnlyList<YearCost> Costs { get; init; } = [];
}

[ExpiredForm]
[RequestSizeLimit(FileLimit * 2)]
public sealed class MetersModel(
    BudgetStore budget, MeterStore store, SavedNotices notices, MeterUndos undos, TimeProvider time) : PageModel
{
    public const int FileLimit = 1024 * 1024;
    private const string NewMeter = "new";
    private const int MostErrors = 10;
    private const int UnitLength = 20;
    private const decimal MostReading = 999_999_999m;

    public ReadingForm Form { get; private set; } = new();
    public Reading? Lower { get; private set; }
    public Reading? Before { get; private set; }
    public List<string> Errors { get; } = [];
    public object? Notice { get; private set; }
    public string? UndoKey { get; private set; }
    public IReadOnlyList<ShownMeter> Shown { get; private set; } = [];
    public IReadOnlyList<UsageRow> Rows { get; private set; } = [];
    public IReadOnlyList<string> Units { get; private set; } = [];
    public string? NewName { get; private set; }
    public string? NewUnit { get; private set; }
    public DateOnly TodayDate => Today(time);
    public bool Connecting { get; private set; }

    public void OnGet(string? melding, string? fout, long meter, string? date, string? undo)
    {
        Load();
        UndoKey = undos.Find(undo) is null ? null : undo;
        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        Form = new ReadingForm { Meter = meter, Date = Clean(date) ?? Input(Today(time)) };
    }

    public IActionResult OnPostReading(ReadingForm form)
    {
        Load();
        Form = form;
        if (Shown.FirstOrDefault(shown => shown.Meter.Id == form.Meter) is not { } chosen)
            Errors.Add("Choose a meter.");

        var value = 0m;
        if (Clean(form.Value) is not { } typed)
            Errors.Add("Type the number on the meter.");
        else if (!Dutch.TryNumber(typed, out value) || value < 0 || value > MostReading)
            Errors.Add("This is not a reading. Type for example 1.234 or 1.234,5.");

        var wrongDate = new Dictionary<string, string>();
        var date = Date(form.Date, "Date", wrongDate);
        if (wrongDate.Count > 0)
            Errors.Add("Enter a valid date.");
        else if (date > Today(time))
            Errors.Add("The date of a reading cannot be after today.");

        if (Errors.Count > 0)
            return Page();

        var meter = Shown.Single(shown => shown.Meter.Id == form.Meter).Meter;
        var reading = new Reading(meter.Id, date, value, form.Answer == NewMeter);
        if (Meters.FallAt(store.Readings()[meter.Id], reading) is { } fall)
        {
            if (fall.Later == reading)
            {
                Lower = reading;
                Before = fall.Earlier;
            }
            else
            {
                Errors.Add($"The reading of {Dutch.Date(fall.Later.Date)} is lower: {Dutch.Number(fall.Later.Value)}.");
                Errors.Add("Check the number and the date.");
            }

            return Page();
        }

        store.AddReadings([reading], CurrentUser.From(User)!.Id);
        return Saved($"Saved: {meter.Name}, {Dutch.Number(value)} {meter.Unit} on {Dutch.Date(date)}.");
    }

    public IActionResult OnPostRemove(long id)
    {
        Load();
        var entered = store.Entered();
        if (entered.FirstOrDefault(other => other.Id == id) is not { Reading: var reading })
        {
            Errors.Add("This reading is already removed.");
            return Page();
        }

        var left = entered.Where(other => other.Id != id && other.Reading.MeterId == reading.MeterId)
            .Select(other => other.Reading);
        if (Meters.FirstFall(left) is { } fall)
        {
            Errors.Add($"Without this reading, the one of {Dutch.Date(fall.Later.Date)} is lower: {Dutch.Number(fall.Later.Value)}.");
            Errors.Add("Remove that one first.");
            return Page();
        }

        var meter = Shown.Single(shown => shown.Meter.Id == reading.MeterId).Meter;
        var text = $"{meter.Name}, {Dutch.Number(reading.Value)} {meter.Unit} on {Dutch.Date(reading.Date)}";
        store.Remove(id, CurrentUser.From(User)!.Id);
        var key = undos.Add(() =>
        {
            if (Meters.FirstFall(store.Readings()[meter.Id].Append(reading)) is not null)
                return $"Not undone: {text} no longer fits between the other readings.";

            store.PutBack(id);
            return $"Undone: {text} is back.";
        });

        return Saved($"Removed: {text}.", key);
    }

    public IActionResult OnPostUndo(string? key)
    {
        Load();
        if (undos.Find(key) is not { } undo)
        {
            Errors.Add("This can no longer be undone here.");
            return Page();
        }

        undos.Remove(key!);
        return Saved(undo());
    }

    public IActionResult OnPostAdd(string? name, string? unit)
    {
        Load();
        NewName = Clean(name);
        NewUnit = Clean(unit) is { } typed ? MeterWords.Unit(typed) : null;
        if (NewName is null)
            Errors.Add("Give the meter a name.");
        else if (NewName.Length > NameLength)
            Errors.Add($"Use at most {NameLength} characters for the name.");
        else if (Shown.Any(shown => shown.Meter.Name.Equals(NewName, StringComparison.OrdinalIgnoreCase)))
            Errors.Add($"There is already a meter {NewName}.");

        if (NewUnit is null)
            Errors.Add("Enter the unit, such as m³ or kWh.");
        else if (NewUnit.Length > UnitLength)
            Errors.Add($"Use at most {UnitLength} characters for the unit.");

        if (Errors.Count > 0)
            return Page();

        store.Add(NewName!, NewUnit!);
        return Saved($"Added: meter {NewName}.");
    }

    public IActionResult OnPostConnect(List<LinkInput> rows)
    {
        Load();
        Connecting = true;
        var meters = Shown.ToDictionary(shown => shown.Meter.Id, shown => shown.Meter);
        var changes = new List<(UsageRow Row, long? Meter, long? Minus)>();
        var chosen = Rows.ToList();
        foreach (var input in rows)
        {
            var at = chosen.FindIndex(other =>
                other.Line.Id == input.Line && other.Block == input.Block && other.Name == input.Row);
            if (at < 0 || !Fits(input.Meter, chosen[at]) || !Fits(input.Minus, chosen[at]))
                return BadRequest();

            var row = chosen[at];
            chosen[at] = row with { Meter = input.Meter, Minus = input.Minus };
            if (input.Minus is not null && input.Meter is null)
                Errors.Add($"{row.Block}, {row.Name}: choose the first meter too.");
            else if (input.Minus is not null && input.Minus == input.Meter)
                Errors.Add($"{row.Block}, {row.Name}: choose two different meters.");
            else if ((input.Meter, input.Minus) != (row.Link?.MeterId, row.Link?.MinusMeterId))
                changes.Add((row, input.Meter, input.Minus));
        }

        if (Errors.Count > 0)
        {
            Rows = chosen;
            return Page();
        }

        foreach (var (row, meter, minus) in changes)
            store.Connect(row.Line.Id, row.Block, row.Name, meter, minus);

        return Saved(changes.Count == 0 ? "Saved. Nothing changed." : "Saved: the meters of the rows.");

        bool Fits(long? id, UsageRow row) =>
            id is not { } chosen || (meters.TryGetValue(chosen, out var meter) && MeterWords.SameUnit(meter.Unit, row.Unit));
    }

    public IActionResult OnPostImport(IFormFile? file)
    {
        Load();
        if (file is null)
            Errors.Add("Choose a file first.");
        else if (file.Length > FileLimit)
            Errors.Add("This file is larger than 1 MB, so nothing is saved.");

        if (Errors.Count > 0)
            return Page();

        string text;
        using (var reader = new StreamReader(file!.OpenReadStream()))
            text = reader.ReadToEnd();

        var read = MeterCsv.Read(text,
            field => Dutch.TryNumber(field, out var number) && number <= MostReading ? number : null, Today(time));
        var problems = read.Errors.ToList();
        var meters = Shown.ToDictionary(shown => shown.Meter.Name, shown => shown.Meter, StringComparer.OrdinalIgnoreCase);
        var stored = store.Readings();
        var known = stored.SelectMany(meter => meter)
            .Select(reading => (reading.MeterId, reading.Date, reading.Value))
            .ToHashSet();
        var removed = store.Removed()
            .Select(entered => (entered.Reading.MeterId, entered.Reading.Date, entered.Reading.Value))
            .ToHashSet();
        var leftOut = 0;
        var added = new List<(MeterRow Row, Reading Reading)>();
        foreach (var row in read.Rows)
        {
            if (!meters.TryGetValue(row.Meter, out var meter))
                problems.Add(new RowError(row.Line, $"Line {row.Line}: there is no meter “{row.Meter}”. Add it first."));
            else if (removed.Contains((meter.Id, row.Date, row.Value)) && !known.Contains((meter.Id, row.Date, row.Value)))
                leftOut++;
            else if (known.Add((meter.Id, row.Date, row.Value)))
                added.Add((row, new Reading(meter.Id, row.Date, row.Value)));
        }

        foreach (var meter in added.GroupBy(pair => pair.Reading.MeterId))
        {
            if (Meters.FirstFall(stored[meter.Key].Concat(meter.Select(pair => pair.Reading))) is not { } fall)
                continue;

            var (row, _) = meter.LastOrDefault(pair => pair.Reading == fall.Later || pair.Reading == fall.Earlier);
            var at = row ?? meter.First().Row;
            problems.Add(new RowError(at.Line,
                $"Line {at.Line}: {at.Meter} goes down on {Dutch.Date(fall.Later.Date)}. For a new meter, type its first reading here and answer “New meter”."));
        }

        if (problems.Count > 0)
        {
            Errors.AddRange(problems.OrderBy(problem => problem.Row).Take(MostErrors).Select(problem => problem.Message));
            if (problems.Count > MostErrors)
                Errors.Add($"And {problems.Count - MostErrors} more lines.");
            return Page();
        }

        store.AddReadings(added.Select(pair => pair.Reading), CurrentUser.From(User)!.Id);
        var before = leftOut == 0 ? "" : $" {Count(leftOut, "reading")} removed before, not added again.";
        return Saved($"Imported: {Count(added.Count, "reading")} added, {read.Rows.Count - added.Count - leftOut} already there.{before}");
    }

    private RedirectResult Saved(string line, string? undo = null) =>
        Redirect($"/budget/meters?melding={notices.Add(new Notice([line]))}{(undo is null ? "" : $"&undo={undo}")}");

    private List<ShownMeter> WithCosts(DateOnly today)
    {
        var readings = store.Readings();
        var year = FirstOfNextMonth(time).Year;
        var costs = Rows.Where(row => row.Link is not null).GroupBy(row => row.Line.Id).SelectMany(line =>
        {
            var calculation = (Calculation)budget.LastCalculationOf(line.Key)!;
            var expected = new List<long>();
            var rows = calculation.Rows.Select(row =>
            {
                if (line.FirstOrDefault(used => used.Block == row.Block && used.Name == row.Name) is not { Link: { } link }
                    || row.Kind != CalcKind.Usage
                    || Meters.Usage(readings[link.MeterId],
                        link.MinusMeterId is { } minus ? readings[minus] : null) is not { PerYear: >= 0 } usage)
                {
                    return row;
                }

                expected.Add(link.MeterId);
                return row with { Quantity = MeterWords.Whole(usage.PerYear!.Value) };
            }).ToList();
            var total = (calculation with { Rows = rows }).WithoutIncompleteRows().PerYear(year);
            var named = BudgetForms.Named(line.First().Line);
            return expected.Distinct().Select(meter => (Meter: meter, Cost: new YearCost(named, line.Key, total)));
        }).ToLookup(cost => cost.Meter, cost => cost.Cost);

        return Shown.Select(shown => shown with { Costs = costs[shown.Meter.Id].ToList() }).ToList();
    }

    private void Load()
    {
        var today = Today(time);
        var readings = store.Entered().ToLookup(entered => entered.Reading.MeterId);
        Shown = store.All().Select(meter =>
        {
            var entries = readings[meter.Id].ToList();
            var own = entries.Select(entered => entered.Reading).ToList();
            var counting = Meters.Counting(own);
            var shown = entries.Select(entered => new ShownReading(entered.Id, entered.Reading,
                    !ReferenceEquals(entered.Reading, own.Last(other => other.Date == entered.Reading.Date))))
                .OrderByDescending(entry => entry.Reading.Date)
                .ToList();
            return new ShownMeter(meter, MeterWords.Usage(own, null, meter.Unit, today), counting.LastOrDefault(), shown);
        }).ToList();

        var links = store.Links();
        Rows = budget.Lines()
            .Where(line => line.StoppedFrom is not { } stopped || stopped > today)
            .SelectMany(line => budget.LastCalculationOf(line.Id) is Calculation calculation
                ? calculation.Rows.Where(row => row.Kind == CalcKind.Usage && row.SharedName is null)
                    .DistinctBy(row => (row.Block, row.Name))
                    .Select(row => new UsageRow(line, row.Block, row.Name, row.Unit, links.FirstOrDefault(link =>
                        link.LineId == line.Id && link.Block == row.Block && link.Row == row.Name)))
                : [])
            .ToList();
        Shown = WithCosts(today);
        Units = Rows.Select(row => row.Unit).OfType<string>().Select(MeterWords.Unit).Append("m³").Append("kWh")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
