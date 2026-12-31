using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed record EarlierCalculation(long Id, string Date, decimal Amount, string Rhythm, bool Opens, bool First,
    IReadOnlyList<string> Changes);

public sealed record MeterProposal(string Words, string Address);

public sealed record RowMeter(long MeterId, string Usage, bool Uncertain, MeterProposal? Proposal);

public sealed record Totals(IReadOnlyList<decimal?> Results, decimal? PerYear, decimal? PerMonth);

[ExpiredForm]
public sealed class CalculationModel(
    BudgetStore store, MeterStore meters, Users users, ReserveReader reserves, SavedNotices notices, TimeProvider time)
    : PageModel
{
    public const int MostRows = 80;
    public const string Kilometres = "Kilometres a year";
    private const decimal Most = 1_000_000_000m;

    public static IReadOnlyList<(CalcKind Kind, string Words)> Kinds { get; } =
    [
        (CalcKind.PerDay, "every day"), (CalcKind.PerMonth, "every month"), (CalcKind.PerYear, "every year"),
        (CalcKind.Usage, "per unit used"), (CalcKind.Distance, "per kilometre driven"), (CalcKind.Wear, "wears out after"),
        (CalcKind.Percent, "percentage"),
    ];

    public BudgetLine Line { get; private set; } = null!;
    public CalcForm? Form { get; private set; }
    public ReadCalculation? Read { get; private set; }
    public Totals? Sum { get; private set; }
    public bool Closed { get; private set; }
    public string? Unfollowed { get; private set; }
    public bool Unsaved { get; private set; }
    public bool Marked { get; private set; }
    public string? Focus { get; private set; }
    public string? Opened { get; private set; }
    public int Year { get; private set; }
    public decimal? Now { get; private set; }
    public object? Notice { get; private set; }
    public List<string> Errors { get; } = [];
    public IReadOnlyList<EarlierCalculation> Earlier { get; private set; } = [];

    public IReadOnlyDictionary<int, RowMeter> RowMeters { get; private set; } = new Dictionary<int, RowMeter>();

    public IActionResult OnGet(long id, string? template, long? earlier, string? melding, string? fout, int[] fill)
    {
        if (!Load(id, out var kept))
            return Missing();

        Notice = fout == "verlopen" ? Host.Notice.Expired : (object?)notices.FindChange(melding);
        var shown = kept.FirstOrDefault(entry => entry.Id == earlier) ?? kept.FirstOrDefault();
        if (shown?.Detail is Calculation calculation)
        {
            Form = CalcForm.Of(calculation.Rows, calculation.Shared);
            if (shown.Id != kept[0].Id)
            {
                Opened = shown.Amount.From is { } counted ? Dutch.Date(counted) : "the start";
                Unsaved = true;
            }
        }
        else if (shown is not null)
            Closed = true;
        else if (Templates.All().FirstOrDefault(other => other.Name == template) is { } chosen)
        {
            Form = CalcForm.Of(chosen.Rows, new Dictionary<string, decimal>());
            Unsaved = true;
        }

        if (Form is not null)
        {
            Form.From = Input(DefaultFrom());
            Form.Seen = Seen();
            Work();
            ReadMeters([]);
            if (Opened is null && fill.Length > 0)
                Fill(fill);
        }

        return Page();
    }

    public IActionResult OnPost(long id, CalcForm form)
    {
        if (!Load(id, out var kept))
            return Missing();
        if (kept.Count > 0 && kept[0].Detail is not Calculation)
        {
            Closed = true;
            return Page();
        }

        if (form.Rows.Count > MostRows)
            return BadRequest();

        Form = form;
        Unsaved = true;
        var (what, at) = Command(form.Do);
        switch (what)
        {
            case "up":
                Move(at, -1);
                break;
            case "down":
                Move(at, 1);
                break;
            case "out" or "back" when at >= 0 && at < form.Rows.Count:
                form.Rows[at].Out = what == "out";
                break;
            case "add":
                Add();
                break;
        }

        form.TidyShared();
        Marked = what == "use";
        Work();
        ReadMeters([]);
        return what == "use" ? Use() : Page();
    }

    private void Fill(int[] rows)
    {
        var filled = new List<int>();
        foreach (var index in rows.Distinct())
        {
            if (!RowMeters.TryGetValue(index, out var meter) || meter.Proposal is null)
                continue;

            Form!.Rows[index].Quantity = Dutch.Number(MeterWords.Whole(Expected(index)!.PerYear!.Value));
            filled.Add(index);
        }

        if (filled.Count == 0)
            return;

        Unsaved = true;
        Work();
        ReadMeters(filled);
    }

    private readonly Dictionary<int, MeterUsage> _expected = [];

    private MeterUsage? Expected(int index) => _expected.GetValueOrDefault(index);

    private void ReadMeters(IReadOnlyList<int> filled)
    {
        var links = meters.Links().Where(link => link.LineId == Line.Id).ToList();
        if (links.Count == 0 || Form is null)
            return;

        var all = meters.All().ToDictionary(meter => meter.Id);
        var readings = meters.Readings();
        var today = Today(time);
        var shown = new Dictionary<int, RowMeter>();
        _expected.Clear();
        for (var index = 0; index < Form.Rows.Count; index++)
        {
            var row = Read!.Calculation.Rows[index];
            if (Form.Rows[index].Out || row.Kind != CalcKind.Usage
                || links.FirstOrDefault(link => link.Block == row.Block && link.Row == row.Name) is not { } link
                || !MeterWords.SameUnit(all[link.MeterId].Unit, row.Unit))
                continue;

            var meter = all[link.MeterId];
            var minus = link.MinusMeterId is { } other ? all[other] : null;
            var own = readings[meter.Id].ToList();
            var less = minus is null ? null : readings[minus.Id].ToList();
            var usage = Meters.Usage(own, less);
            MeterProposal? proposal = null;
            var uncertain = false;
            if (usage is { PerYear: >= 0 } expected)
            {
                _expected[index] = expected;
                uncertain = !expected.FullYear
                    && Meters.Seasonal(row.Block, row.Name, meter.Name, minus?.Name ?? "");
                var quantity = MeterWords.Whole(expected.PerYear!.Value);
                if (Meters.Differs(quantity, row.Quantity) && quantity != row.Quantity)
                {
                    var more = DifferencePerMonth(index, quantity) is { } difference
                        ? $": {Dutch.MoreOrLess(difference)} per month"
                        : "";
                    var fills = string.Concat(filled.Append(index).Select(number => $"&fill={number}"));
                    proposal = new MeterProposal(
                        $"At this rate it will be {MeterWords.Quantity(quantity, row.Unit!)}{more}",
                        $"/budget/regel/{Line.Id}/berekening?{fills[1..]}");
                }
            }

            shown[index] = new RowMeter(meter.Id,
                MeterWords.Usage(own, less, row.Unit!, today), uncertain, proposal);
        }

        RowMeters = shown;
    }

    private decimal? DifferencePerMonth(int index, decimal quantity)
    {
        var now = Read!.Calculation;
        var row = now.Rows[index];
        if (row.Price is null || row.Quantity is null)
            return null;

        var then = now with { Rows = now.Rows.Select((other, at) => at == index ? other with { Quantity = quantity } : other).ToList() };
        try
        {
            return (then.WithoutIncompleteRows().PerYear(Year) - now.WithoutIncompleteRows().PerYear(Year)) / 12;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static (string What, int Row) Command(string? command)
    {
        var parts = (command ?? "calculate").Split(':');
        return (parts[0], parts.Length > 1 && int.TryParse(parts[1], out var row) ? row : -1);
    }

    public static string WordsOf(CalcKind kind) => Kinds.Single(other => other.Kind == kind).Words;

    public bool CanMove(int index, int step) => Neighbour(index, step) >= 0;

    public string? ResultWords(int index)
    {
        if (!IsIncomplete(index))
            return null;
        if (Read!.Wrong.Any(wrong => wrong.Row == index)
            || (Form!.Rows[index].Shared is { } name && Read.WrongShared.Contains(name)))
            return "not a number";

        var row = Read.Calculation.Rows[index];
        return Read.Calculation.Missing[index] switch
        {
            "the price" => "no price",
            "how much" => "no amount",
            "how long it lasts" => "no lifetime",
            "how far one unit of fuel goes" => $"no {row.Unit} per litre",
            var shared => $"no {shared!.ToLowerInvariant()}",
        };
    }

    public int Incomplete => Form!.Rows.Select((_, index) => index).Count(IsIncomplete);

    public static string IncompleteWords(int rows) => rows == 1 ? "1 row is not complete" : $"{rows} rows are not complete";

    private bool IsIncomplete(int index) =>
        Read!.Wrong.Any(wrong => wrong.Row == index) || Read.Calculation.Missing[index] is not null;

    public bool Mark(int index, string field)
    {
        if (!Marked || !IsIncomplete(index))
            return false;
        if (Read!.Wrong.Contains((index, field)))
            return true;

        var row = Read.Calculation.Rows[index];
        return field switch
        {
            "Price" => row.Price is null,
            "Quantity" => row.Quantity is null,
            _ => row.PerUnit is null or 0m,
        };
    }

    public bool MarkShared(SharedInput shared) => Marked && NeedsShared(shared.Name!);

    private bool NeedsShared(string name) =>
        Read!.WrongShared.Contains(name) || Read.Calculation.Missing.Contains(name);

    public decimal? Subtotal(string block)
    {
        var results = Form!.Rows.Select((row, index) => (row, index))
            .Where(pair => pair.row.Block == block)
            .Select(pair => Sum!.Results[pair.index])
            .OfType<decimal>()
            .ToList();
        return results.Count == 0 ? null : results.Sum();
    }

    private string? FirstMissing()
    {
        var form = Form!;
        for (var number = 0; number < form.Shared.Count; number++)
        {
            if (NeedsShared(form.Shared[number].Name!))
                return $"Shared[{number}].Value";
        }

        for (var index = 0; index < form.Rows.Count; index++)
        {
            if (form.Rows[index].Out)
                continue;
            if (string.IsNullOrWhiteSpace(form.Rows[index].Name))
                return $"Rows[{index}].Name";
            if (Fields(index).FirstOrDefault(field => Mark(index, field)) is { } missing)
                return $"Rows[{index}].{missing}";
        }

        if (Sum!.PerYear is not null)
            return null;
        if (form.Shared.Count > 0 && Clean(form.Shared[0].Value) is null
            && Read!.Kept.Rows.Any(row => row.SharedName == form.Shared[0].Name))
            return "Shared[0].Value";

        var first = form.Rows.FindIndex(row => !row.Out);
        return first < 0 ? null : $"Rows[{first}].{Fields(first).First()}";
    }

    private IEnumerable<string> Fields(int index)
    {
        var row = Form!.Rows[index];
        var kind = row.Read();
        if (kind is CalcKind.Usage or CalcKind.Distance or CalcKind.Wear && row.Shared is null)
            yield return "Quantity";
        if (kind is CalcKind.Distance or CalcKind.Wear)
            yield return "PerUnit";
        yield return "Price";
    }

    private void Work()
    {
        Year = DateOnly.TryParseExact(Form!.From, DateFormat, out var from) ? from.Year : DefaultFrom().Year;
        Read = ReadCalculation.Of(Form);
        try
        {
            var calculation = Read.Calculation;
            var results = calculation.Results(Year);
            var any = results.Any(result => result is not null);
            var complete = calculation.WithoutIncompleteRows();
            Sum = new Totals(results,
                any ? complete.PerYear(Year) : null,
                any ? complete.For(Rhythm.Monthly, Year) : null);
        }
        catch (OverflowException)
        {
            Errors.Add("These numbers are too large to add up.");
            Sum = new Totals(new decimal?[Form.Rows.Count], null, null);
        }
    }

    private IActionResult Use()
    {
        var form = Form!;
        var calculation = Read!.Kept;
        var missing = Read.Calculation.Missing;
        for (var index = 0; index < form.Rows.Count; index++)
        {
            var row = Read.Calculation.Rows[index];
            var label = $"{row.Block}, {row.Name}";
            if (form.Rows[index].Out)
                continue;
            if (string.IsNullOrWhiteSpace(row.Name))
                Errors.Add($"Give each row of {row.Block} a name.");
            if (Read.Wrong.Any(wrong => wrong.Row == index))
                Errors.Add($"{label}: this is not a number. Type for example 1.234,50 or 0,12345.");
            else if (missing[index] is { } what && what != row.SharedName)
                Errors.Add($"{label}: {what} is missing.");
        }

        foreach (var shared in form.Shared.Where(shared => NeedsShared(shared.Name!)))
        {
            Errors.Add(Read.WrongShared.Contains(shared.Name!)
                ? $"{shared.Name}: this is not a number."
                : $"{shared.Name} is missing.");
        }

        if (calculation.Rows.Count == 0)
            Errors.Add("Add a row first.");
        else if (Errors.Count == 0 && Sum!.PerYear is null)
        {
            Errors.Add("Nothing is filled in yet.");
            Errors.Add("Type a price at each row that you have, and how much where the row asks for it. The other rows can stay empty.");
        }

        Focus = Errors.Count > 0 ? FirstMissing() : null;

        var from = Date(form.From, "From", new Dictionary<string, string>());
        string? wrongDate = null;
        if (from == default)
            wrongDate = "Counts from: enter a valid date.";
        else if (from < Line.Start)
            wrongDate = $"The line starts on {Dutch.Date(Line.Start.Value)}. Choose that date or a later one.";
        else if (from >= Line.StoppedFrom)
            wrongDate = $"The line stops on {Dutch.Date(Line.StoppedFrom.Value)}. A new amount must start earlier.";
        if (wrongDate is not null)
        {
            Errors.Add(wrongDate);
            Focus ??= "From";
        }

        if (Errors.Count == 0 && Sum!.PerYear is < 0)
            Errors.Add("The total is below zero. A line cannot have an amount below zero.");
        if (Errors.Count == 0 && Sum!.PerYear >= Most)
            Errors.Add("These numbers are too large to add up.");
        if (Errors.Count > 0)
            return Page();

        if (form.Seen != Seen())
            return Conflict();

        var before = Line;
        var rhythm = (before.IgnoringStop(from) ?? before.Versions[^1]).Rhythm;
        long change;
        try
        {
            change = store.UseCalculation(before.Id, calculation, rhythm, from, CurrentUser.From(User)!.Id, form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            return Conflict();
        }

        var lines = store.Lines();
        var after = lines.Single(line => line.Id == before.Id);
        var old = before.IgnoringStop(from);
        var version = after.IgnoringStop(from)!;
        var earlier = lines.Select(line => line.Id == before.Id ? before : line).ToList();
        var notice = new ChangeNotice($"Saved: {Named(after)}", old is null ? null : AmountText.Of(old), AmountText.Of(version),
            From(from, after.NextChangeAfter(from)),
            ChangeNotice.TotalOf(after.Owner, earlier, lines, from, store.Incomes(), reserves.Read()),
            ChangeNotice.See(after.Owner, from), null,
            before.On(from) is null ? null : IndexModel.UndoOf(after, null, [], [change]));
        return Redirect($"/budget/regel/{before.Id}/berekening?melding={notices.Add(notice)}");
    }

    private PageResult Conflict()
    {
        var last = BudgetForms.History(store.Changes().Where(change => change.LineId == Line.Id), users, time)[0];
        Load(Line.Id, out _);
        Errors.Add($"{last.Who} changed this line while you were busy. Nothing is saved.");
        Errors.Add($"{last.What}.");
        Errors.Add("What you typed is still here. Press “Use in the budget” again if it is still right.");
        Form!.Seen = Seen();
        ModelState.Clear();
        return Page();
    }

    private void Move(int index, int step)
    {
        var other = Neighbour(index, step);
        if (other >= 0)
            (Form!.Rows[index], Form.Rows[other]) = (Form.Rows[other], Form.Rows[index]);
    }

    private int Neighbour(int index, int step)
    {
        var rows = Form!.Rows;
        if (index < 0 || index >= rows.Count)
            return -1;

        for (var other = index + step; other >= 0 && other < rows.Count; other += step)
        {
            if (rows[other].Block == rows[index].Block && !rows[other].Out)
                return other;
        }

        return -1;
    }

    private void Add()
    {
        var form = Form!;
        var added = form.New;
        var name = Clean(added.Name);
        var block = Clean(added.Block) ?? form.Rows.LastOrDefault()?.Block ?? "Costs";
        var unit = Clean(added.Unit);
        if (name is null)
            Errors.Add("New row: enter a name.");
        if (!Enum.TryParse<CalcKind>(added.Kind, out var kind) || !Enum.IsDefined(kind))
            Errors.Add("New row: choose what kind of row it is.");
        else if (kind == CalcKind.Usage && unit is null)
            Errors.Add("New row: enter the unit, such as m³ or kWh.");
        if (name?.Length > NameLength || block.Length > NameLength || unit?.Length > NameLength)
            Errors.Add($"New row: use at most {NameLength} characters.");
        if (form.Rows.Count >= MostRows)
            Errors.Add($"A calculation has at most {MostRows} rows.");
        if (Errors.Count > 0)
            return;

        var driven = kind is CalcKind.Distance or CalcKind.Wear;
        var last = form.Rows.FindLastIndex(row => row.Block == block);
        form.Rows.Insert(last < 0 ? form.Rows.Count : last + 1, new CalcRowInput
        {
            Block = block, Name = name, Kind = kind.ToString(),
            Unit = driven ? "km" : kind == CalcKind.Usage ? unit : null,
            Shared = driven ? Kilometres : null,
        });
        form.New = new NewCalcRow();
    }

    private bool Load(long id, out IReadOnlyList<KeptCalculation> kept)
    {
        kept = [];
        if (store.Lines().SingleOrDefault(line => line.Id == id) is not { } found)
            return false;

        Line = found;
        kept = store.CalculationsOf(id);
        var today = Today(time);
        Unfollowed = store.TypedSince(id) is { } typed
            ? $"{NoLongerFollows(typed, today)} Use the calculation{(typed > today ? " from that date" : "")} to follow it again."
            : null;
        Now = Line.On(today) is { } version
            ? Math.Abs(BudgetLine.PerYear(Line.Kind, version)) / 12
            : null;
        Earlier = Compared(kept);
        return true;
    }

    private static List<EarlierCalculation> Compared(IReadOnlyList<KeptCalculation> kept) => kept
        .Select((entry, index) =>
        {
            var before = kept.Skip(index + 1).Select(other => other.Detail).OfType<Calculation>().FirstOrDefault();
            var changes = entry.Detail is Calculation now && before is not null
                ? CalculationChanges.Between(before, now).Select(Words).ToList()
                : [];
            return new EarlierCalculation(entry.Id,
                entry.Amount.From is { } from ? Dutch.Date(from) : "From the start",
                entry.Amount.Amount, Dutch.Rhythm(entry.Amount.Rhythm), entry.Detail is Calculation, before is null, changes);
        })
        .ToList();

    private static string Words(CalcChange change)
    {
        var row = change.Block.Length == 0 ? change.Name : $"{change.Block}, {change.Name}";
        return change.Kind switch
        {
            CalcChangeKind.Added => $"{row}: row added",
            CalcChangeKind.Removed => $"{row}: row taken away",
            CalcChangeKind.Price => $"{row}: price {Value(change.Before)} → {Value(change.After)}",
            _ => $"{row}: usage {Value(change.Before)} → {Value(change.After)}{(change.Unit is null ? "" : $" {change.Unit}")}",
        };
    }

    private static string Value(decimal? number) => number is { } value ? Dutch.Number(value) : "nothing";

    private DateOnly DefaultFrom()
    {
        var next = ChangeFrom(time);
        return Line.Start is { } start && start > next ? start : next;
    }

    private long Seen() => store.Changes().Where(change => change.LineId == Line.Id).Select(change => change.Id)
        .DefaultIfEmpty().Max();

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "This budget line does not exist.",
    };
}
