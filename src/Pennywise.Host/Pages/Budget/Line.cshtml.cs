using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed class LineForm
{
    public string? Amount { get; set; }
    public string? Every { get; set; }
    public string? Unit { get; set; }
    public string? Kind { get; set; }
    public string? Group { get; set; }
    public string? Name { get; set; }
    public string? Part { get; set; }
    public string? Owner { get; set; }
    public string? NewOwner { get; set; }
    public string? From { get; set; }
    public string? Note { get; set; }
    public string? StopFrom { get; set; }
    public string? StopNote { get; set; }
    public long Seen { get; set; }
}

[ExpiredForm]
public sealed class LineModel(BudgetStore store, Users users, SavedNotices notices, TimeProvider time) : PageModel
{
    public const string Months = "months";
    public const string Weeks = "weeks";
    public const string Years = "years";

    private const int MostEvery = 600;

    public BudgetLine? Line { get; private set; }
    public LineForm Form { get; private set; } = new();
    public Dictionary<string, string> Errors { get; } = [];
    public Notice? Notice { get; private set; }
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public IReadOnlyList<string> Groups { get; private set; } = [];
    public IReadOnlyList<HistoryEntry> History { get; private set; } = [];

    public static string KindLabel(LineKind kind) => kind switch
    {
        LineKind.Bill => "Rekening",
        LineKind.Reserve => "Reserve",
        LineKind.Saving => "Sparen",
        LineKind.Refund => "Teruggave",
        _ => kind.ToString(),
    };

    public IActionResult OnGet(long? id, string? melding, string? fout)
    {
        if (!Load(id))
            return Missing();

        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        Form = Stored();
        return Page();
    }

    public IActionResult OnPost(long? id, LineForm form)
    {
        if (!Load(id))
            return Missing();

        Form = form;
        if (Line is not null)
            Form.StopFrom ??= Input(FirstOfNextMonth(time));

        return Line is null ? Add() : Change(Line);
    }

    public IActionResult OnPostStop(long? id, LineForm form)
    {
        if (!Load(id) || Line is not { } line)
            return Missing();

        if (form.Seen != Seen(line.Id))
            return Conflict(form);

        Form = Stored();
        Form.StopFrom = form.StopFrom;
        Form.StopNote = form.StopNote;
        var from = Date(form.StopFrom, "StopFrom", Errors);
        Length(form.StopNote, "StopNote", NoteLength, Errors);
        if (!Errors.ContainsKey("StopFrom"))
        {
            if (from < line.Start)
                Errors["StopFrom"] = $"De regel begint op {Dutch.Date(line.Start.Value)}. Kies die datum of een latere.";
            else if (from == line.StoppedFrom)
                Errors["StopFrom"] = "De regel stopt al op die datum.";
        }

        if (Errors.Count > 0)
            return Page();

        try
        {
            store.StopLine(line.Id, from, UserId, Clean(form.StopNote), form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            return Conflict(form);
        }

        var start = line.StoppedFrom is { } old && old < from ? old : from;
        DateOnly? until = line.StoppedFrom is { } other ? (other > from ? other : from) : null;
        return Saved(line.Id, line, start, until, [$"De regel stopt vanaf {Dutch.Date(from)}."]);
    }

    private IActionResult Add()
    {
        var version = ReadAmount();
        var (group, name, part) = ReadNames();
        var owner = Clean(Form.NewOwner) is null && Form.Owner == BudgetView.Joint
            ? BudgetView.Joint
            : BudgetForms.Owner(Form.Owner, Form.NewOwner, Owners);
        if (owner.Length == 0)
            Errors["Owner"] = "Kies van wie de regel is.";
        Length(owner, "Owner", NameLength, Errors);
        if (!Enum.TryParse<LineKind>(Form.Kind, out var kind) || !Enum.IsDefined(kind))
            Errors["Kind"] = "Kies een soort.";

        if (Errors.Count > 0)
            return Page();

        var id = store.AddLine(new NewLine(owner, group, name, part, kind, version), UserId, Clean(Form.Note), Form.Seen);
        var from = version.From!.Value;
        return Saved(id, null, from, null, [Read(version)]);
    }

    private IActionResult Change(BudgetLine line)
    {
        if (Form.Seen != Seen(line.Id))
            return Conflict(Form);

        var version = ReadAmount();
        var (group, name, part) = ReadNames();
        var from = version.From ?? default;
        var current = Errors.ContainsKey("From") ? null : line.IgnoringStop(from);
        var newAmount = current is null || (current.Amount, current.Rhythm) != (version.Amount, version.Rhythm);
        if (newAmount && !Errors.ContainsKey("From") && from >= line.StoppedFrom)
            Errors["From"] = $"De regel stopt op {Dutch.Date(line.StoppedFrom.Value)}. Een nieuw bedrag moet eerder beginnen.";

        if (Errors.Count > 0)
            return Page();

        var renamed = (group, name, part) != (line.Group, line.Name, line.Part);
        if (!renamed && !newAmount)
        {
            var nothing = new List<string> { "Er is niets veranderd, dus er is niets opgeslagen.", Read(version) };
            if (Clean(Form.Note) is not null)
                nothing.Add("De notitie is niet bewaard.");
            Notice = new Notice(nothing);
            return Page();
        }

        try
        {
            store.ChangeLine(line.Id, group, name, part, newAmount ? version : null, Clean(Form.Note), UserId, Form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            return Conflict(Form);
        }

        var lines = new List<string>();
        if (renamed)
            lines.Add("De naam is aangepast, ook voor eerdere datums.");
        if (!newAmount)
        {
            lines.Add("Aan de bedragen verandert niets.");
            return Redirected(line.Id, new Notice(["Opgeslagen.", .. lines]));
        }

        lines.Add(Read(version));
        var after = store.Lines().Single(other => other.Id == line.Id);
        return Saved(line.Id, line, from, after.NextChangeAfter(from), lines);
    }

    private IActionResult Saved(long id, BudgetLine? before, DateOnly from, DateOnly? until, List<string> extra)
    {
        var lines = store.Lines();
        var after = lines.Single(line => line.Id == id);
        var perYear = after.PerYear(from) - (before?.PerYear(from) ?? 0m);
        var total = BudgetView.Of(lines, store.Incomes(), after.Owner, from).All.Total;
        var whose = IndexModel.Label(after.Owner);

        var text = new List<string> { "Opgeslagen." };
        text.AddRange(extra);
        text.Add($"Dit verandert de periode {Period(from, until)}.");
        if (until is { } next && next != after.StoppedFrom && after.On(next) is { } later)
            text.Add($"Vanaf {Dutch.Date(next)} geldt {Dutch.Euro(later.Amount)} {Dutch.Rhythm(later.Rhythm)}.");
        text.Add($"Verschil voor deze regel: {Dutch.Change(perYear / 12)} per maand, {Dutch.Change(perYear)} per jaar.");
        text.Add($"Verschil voor het totaal ({whose}): {Dutch.Change(perYear / 12)} per maand, {Dutch.Change(perYear)} per jaar.");
        text.Add($"Het totaal is dan {Dutch.Euro(total.PerMonth)} per maand, {Dutch.Euro(total.PerYear)} per jaar.");

        return Redirected(id, new Notice(text, new NoticeLink(
            $"Bekijk het budget op {Dutch.Date(from)}",
            $"/budget?van={Uri.EscapeDataString(after.Owner)}&datum={Input(from)}")));
    }

    private RedirectResult Redirected(long id, Notice notice) => Redirect($"/budget/regel/{id}?melding={notices.Add(notice)}");

    private IActionResult Conflict(LineForm typed)
    {
        var last = History[0];
        var lines = new List<string>
        {
            $"{last.Who} heeft deze regel gewijzigd terwijl je bezig was. Er is niets opgeslagen.",
            $"{last.What}.",
            "Hieronder staat de regel zoals die nu is. Vul je wijziging opnieuw in als die nog nodig is.",
        };
        if (Clean(typed.Amount) is { } amount)
            lines.Add($"Je had als bedrag ingevuld: “{amount}”.");
        if (Clean(typed.Name) is { } name)
            lines.Add($"Je had als naam ingevuld: “{name}”.");

        if (Clean(typed.From) is { } from)
            lines.Add($"Je had als “Geldt vanaf” ingevuld: {from}.");

        Errors.Clear();
        Form = Stored();
        if (typed.Unit is not null)
            lines.AddRange(OtherTypedValues(typed, Form));
        Notice = new Notice(lines);
        Form.StopFrom = typed.StopFrom ?? Form.StopFrom;
        Form.Note = typed.Note;
        Form.StopNote = typed.StopNote;
        ModelState.Clear();
        return Page();
    }

    private static IEnumerable<string> OtherTypedValues(LineForm typed, LineForm stored)
    {
        if (Clean(typed.Group) is { } group && group != stored.Group)
            yield return $"Je had als groep ingevuld: “{group}”.";

        var part = Clean(typed.Part);
        if (part != stored.Part)
            yield return part is null ? "Je had het onderdeel leeggemaakt." : $"Je had als onderdeel ingevuld: “{part}”.";

        if ((Clean(typed.Every), typed.Unit) != (stored.Every, stored.Unit))
            yield return $"Je had als “Elke” ingevuld: “{Clean(typed.Every)}”, met als periode {UnitLabel(typed.Unit)}.";
    }

    private static string UnitLabel(string? unit) => unit switch
    {
        Weeks => "weken",
        Years => "jaren",
        _ => "maanden",
    };

    private AmountVersion ReadAmount()
    {
        var amount = BudgetForms.Amount(Form.Amount, Errors);
        var rhythm = Rhythm.Monthly;
        var most = Form.Unit == Years ? MostEvery / 12 : MostEvery;
        if (!int.TryParse(Form.Every, out var every) || every < 1 || every > most)
            Errors["Every"] = $"Vul een heel getal in van 1 tot en met {most}.";
        else if (Form.Unit == Months)
            rhythm = Rhythm.EveryMonths(every);
        else if (Form.Unit == Years)
            rhythm = Rhythm.EveryMonths(every * 12);
        else if (Form.Unit == Weeks)
            rhythm = Rhythm.EveryWeeks(every);
        else
            Errors["Every"] = "Kies maanden, weken of jaren.";

        var from = Date(Form.From, "From", Errors);
        Length(Form.Note, "Note", NoteLength, Errors);
        return new AmountVersion(amount, rhythm, Errors.ContainsKey("From") ? null : from);
    }

    private (string Group, string Name, string? Part) ReadNames()
    {
        var group = Clean(Form.Group);
        var name = Clean(Form.Name);
        var part = Clean(Form.Part);
        if (group is null)
            Errors["Group"] = "Vul een groep in.";
        if (name is null)
            Errors["Name"] = "Vul een naam in.";
        Length(group, "Group", NameLength, Errors);
        Length(name, "Name", NameLength, Errors);
        Length(part, "Part", NameLength, Errors);
        return (group ?? "", name ?? "", part);
    }

    private string Read(AmountVersion version) =>
        $"Je typte “{Form.Amount!.Trim()}”. Gelezen als {Dutch.Euro(version.Amount)} {Dutch.Rhythm(version.Rhythm)}.";

    private LineForm Stored()
    {
        var from = FirstOfNextMonth(time);
        if (Line is null)
            return new LineForm
            {
                Every = "1", Unit = Months, Kind = nameof(LineKind.Bill), Owner = BudgetView.Joint, From = Input(from),
                Seen = _changes.Select(change => change.Id).DefaultIfEmpty().Max(),
            };

        if (Line.Start > from)
            from = Line.Start.Value;
        var version = Line.IgnoringStop(from)!;
        var (every, unit) = version.Rhythm switch
        {
            { Weeks: > 0 } rhythm => (rhythm.Weeks, Weeks),
            { Months: var months } when months % 12 == 0 => (months / 12, Years),
            var rhythm => (rhythm.Months, Months),
        };
        return new LineForm
        {
            Amount = Input(version.Amount), Every = every.ToString(), Unit = unit, Group = Line.Group, Name = Line.Name,
            Part = Line.Part, From = Input(from), StopFrom = Input(FirstOfNextMonth(time)), Seen = Seen(Line.Id),
        };
    }

    private bool Load(long? id)
    {
        var changes = store.Changes();
        var lines = store.Lines();
        Owners = BudgetView.Owners(lines, store.Incomes());
        Groups = lines.Select(line => line.Group).Distinct().Order(StringComparer.CurrentCulture).ToList();
        Line = lines.SingleOrDefault(line => line.Id == id);
        History = BudgetForms.History(changes.Where(change => id is not null && change.LineId == id), users, time);
        _changes = changes;
        return id is null || Line is not null;
    }

    private IReadOnlyList<Change> _changes = [];

    private long Seen(long id) => _changes.Where(change => change.LineId == id).Select(change => change.Id).DefaultIfEmpty().Max();

    private string UserId => CurrentUser.From(User)!.Id;

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "Deze budgetregel bestaat niet.",
    };
}
