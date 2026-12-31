using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

[ExpiredForm]
public sealed class IndexModel(BudgetStore store, Users users, ReserveReader reserves, SavedNotices notices, TimeProvider time) : PageModel
{
    private IReadOnlyList<BudgetLine> _lines = [];
    private IReadOnlyList<string> _persons = [];
    private IReadOnlyDictionary<(long, long), bool> _together = new Dictionary<(long, long), bool>();
    private Row? _opened;
    private string? _date;
    private ReserveBook? _book;

    private ReserveBook Book => _book ??= reserves.Read();

    public bool Empty { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly Date { get; private set; }
    public string Owner { get; private set; } = BudgetView.Joint;
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public BudgetView View { get; private set; } = null!;
    public List<string> Warnings { get; } = [];
    public object? Notice { get; private set; }
    public int Lines { get; private set; }
    public IReadOnlySet<long> Holding { get; private set; } = new HashSet<long>();
    public HashSet<string> OpenGroups { get; } = [];
    public IReadOnlySet<long> Calculated { get; private set; } = new HashSet<long>();

    public void OnGet(string? datum, string? van, string? melding, string? fout, long? regel, string? bedrag,
        string? vanaf, string[] open)
    {
        Load(datum, van);
        Notice = fout == "verlopen" ? Host.Notice.Expired : (object?)notices.FindChange(melding) ?? notices.Find(melding);
        OpenGroups.UnionWith(open);

        if (_lines.SingleOrDefault(line => line.Id == regel) is { } line)
        {
            DateOnly? asked = DateOnly.TryParseExact(vanaf, DateFormat, out var at) && !(at < line.Start) ? at : null;
            var form = Stored(line, asked ?? DefaultFrom(line));
            if (Dutch.TryAmount(bedrag ?? "", out var amount))
                form.Amount = Input(amount);
            Show(line, form, new Dictionary<string, string>(), []);
        }
    }

    public IActionResult OnPost(string? datum, string? van, RowForm form)
    {
        Load(datum, van);
        if (_lines.SingleOrDefault(other => other.Id == form.Line) is not { } line)
            return Missing();

        OpenGroups.UnionWith(form.Open);
        var ticked = form.Also.Where(id => id != line.Id).Distinct().ToList();
        if (LastChanged(ticked.Prepend(line.Id), form.Seen) is { } changed)
            return Conflict(line, changed, form);

        var errors = new Dictionary<string, string>();
        var amount = BudgetForms.Amount(form.Amount, errors);
        var rhythm = ReadRhythm(form.Every, form.Unit, errors);
        var from = BudgetForms.Date(form.From, "From", errors);
        if (!errors.ContainsKey("From"))
        {
            if (from < line.Start)
                errors["From"] = $"The line starts on {Dutch.Date(line.Start.Value)}. Choose that date or a later one.";
            else if (from >= line.StoppedFrom)
                errors["From"] = $"The line stops on {Dutch.Date(line.StoppedFrom.Value)}. A new amount must start earlier.";
        }

        var offers = errors.ContainsKey("From") ? [] : Offers(line.Id, from);
        if (!errors.ContainsKey("From"))
        {
            var others = ticked.Where(id => offers.All(offer => offer.Line.Id != id))
                .Select(id => _lines.SingleOrDefault(other => other.Id == id))
                .OfType<BudgetLine>()
                .Select(Named)
                .ToList();
            if (others.Count > 0)
                errors["Also"] = $"On {Dutch.Date(from)}, {And(others)} cannot change with this line: it is not the same on that date. "
                    + "Nothing is saved.";
        }

        if (errors.Count > 0)
        {
            Show(line, form, errors, []);
            return Page();
        }

        var version = new AmountVersion(amount, rhythm, from);
        var old = line.On(from)!;
        if ((old.Amount, old.Rhythm) == (amount, rhythm))
            return Back(line, form.Open, notices.Add(ChangeNotice.Unchanged()));

        var ids = ticked.Prepend(line.Id).ToList();
        var leftOut = offers.Select(offer => offer.Line.Id).Where(id => form.Offered.Contains(id) && !ids.Contains(id)).ToList();
        IReadOnlyList<long> changes;
        try
        {
            changes = store.ChangeAmounts(ids, leftOut, version, UserId, form.Seen);
        }
        catch (ChangedMeanwhileException exception)
        {
            Load(datum, van);
            return Conflict(line, exception.LineId ?? line.Id, form);
        }

        var after = store.Lines();
        var other = Dutch.OtherReading(form.Amount!) is { } reading && reading != amount
            ? new NoticeLink($"I meant {Dutch.Euro(reading)}", Address(line.Owner, null,
                ("regel", $"{line.Id}"), ("bedrag", Input(reading)), ("vanaf", Input(from))) + $"#regel-{line.Id}")
            : null;
        var notice = new ChangeNotice($"Saved: {Names(ids)}", AmountText.Of(old), AmountText.Of(version),
            When(ids, after, from), Total(line.Owner, _lines, after, from),
            ChangeNotice.See(line.Owner, from), other, UndoOf(line, _date, form.Open, changes))
        {
            Rows = ChangedRows(ids, after, from),
        };
        return Back(line, form.Open, notices.Add(notice));
    }

    public IActionResult OnPostUndo(string? datum, string? van, long[] change, string[] open)
    {
        Load(datum, van);
        OpenGroups.UnionWith(open);
        var made = store.Changes().Where(entry => change.Contains(entry.Id)).ToList();
        var ids = made.Select(entry => entry.LineId).OfType<long>().Distinct().ToList();
        if (ids.Count == 0 || made.Count != change.Length
            || made.Any(entry => entry.Kind != ChangeKind.AmountChanged || entry.Old is null))
            return BadRequest();

        var line = _lines.Single(other => other.Id == ids[0]);
        IReadOnlyList<long> changes;
        try
        {
            changes = store.Undo(change, UserId);
        }
        catch (ChangedMeanwhileException exception)
        {
            Load(datum, van);
            line = _lines.Single(other => other.Id == ids[0]);
            var changed = _lines.Single(other => other.Id == exception.LineId);
            var last = History(changed.Id)[0];
            Notice = new Notice([
                $"{last.Who} changed {Named(changed)} after this save. Nothing is undone.",
                $"{last.What}.",
            ]);
            OpenGroups.Add(line.Group);
            return Page();
        }

        var (old, now) = (made[0].Old!, made[0].New!);
        var from = now.From!.Value;
        var after = store.Lines();
        var notice = new ChangeNotice($"Undone: {Names(ids)}",
            new AmountText(now.Amount!.Value, Dutch.Rhythm(now.Rhythm!.Value)),
            new AmountText(old.Amount!.Value, Dutch.Rhythm(old.Rhythm!.Value)),
            When(ids, after, from), Total(line.Owner, _lines, after, from), ChangeNotice.See(line.Owner, from), null,
            UndoOf(line, _date, open, changes))
        {
            Rows = ChangedRows(ids, after, from),
        };
        return Back(line, open, notices.Add(notice));
    }

    public Row Row(long id)
    {
        if (_opened?.Id == id)
            return _opened;

        var line = _lines.Single(other => other.Id == id);
        var from = DefaultFrom(line);
        var form = Stored(line, from);
        return new Row(id, form, Offers(id, from), new Dictionary<string, string>(), [], false, Date, Calculated.Contains(id));
    }

    public string Action(long id) => Address(Owner, _date) + $"#regel-{id}";

    public static string Label(string owner) => owner == BudgetView.Joint ? "Joint" : owner;

    private void Load(string? datum, string? van)
    {
        Warnings.Clear();
        _lines = store.Lines();
        _persons = users.Persons();
        _together = store.ChangedTogether();
        var incomes = store.Incomes();
        Empty = _lines.Count == 0;
        Owners = BudgetView.Owners(_lines, incomes);
        Today = BudgetForms.Today(time);
        Date = Today;

        if (!string.IsNullOrEmpty(datum))
        {
            if (DateOnly.TryParseExact(datum, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                (Date, _date) = (date, datum);
            else
                Warnings.Add($"That date is not right: “{datum}”. You see the budget of today.");
        }

        if (!string.IsNullOrEmpty(van))
        {
            if (Owners.Contains(van))
                Owner = van;
            else
                Warnings.Add($"There is no budget of “{van}”. You see the joint budget.");
        }

        View = BudgetView.Of(_lines, incomes, Owner, Date, Book.Added(_lines, Date));
        Holding = Book.Holding(_lines, Date);
        var calculated = new HashSet<long>(store.CalculatedLines(Date));
        calculated.UnionWith(store.CalculatedLines(DateOnly.MaxValue));
        Calculated = calculated;
        Lines = _lines.Count(line => line.Owner == Owner && line.On(Date) is not null);
    }

    private void Show(BudgetLine line, RowForm form, IReadOnlyDictionary<string, string> errors, IReadOnlyList<string> messages)
    {
        var from = DateOnly.TryParseExact(form.From, DateFormat, out var typed) && line.On(typed) is not null
            ? typed
            : DefaultFrom(line);
        var offers = Offers(line.Id, from);
        if (form.Offered.Length > 0 || form.Also.Length > 0)
        {
            offers = offers.Select(offer => form.Offered.Contains(offer.Line.Id)
                ? offer with { Ticked = form.Also.Contains(offer.Line.Id) }
                : offer with { Ticked = false }).ToList();
        }

        form.Seen = LastChange();
        _opened = new Row(line.Id, form, offers, errors, messages, true, Date, Calculated.Contains(line.Id));
        OpenGroups.Add(line.Group);
    }

    private IActionResult Conflict(BudgetLine typedFor, long changedId, RowForm typed)
    {
        var line = _lines.Single(other => other.Id == typedFor.Id);
        var changed = _lines.Single(other => other.Id == changedId);
        var last = History(changed.Id)[0];
        var messages = new List<string>
        {
            $"{last.Who} changed {Named(changed)} while you were busy. Nothing is saved.",
            $"{last.What}.",
        };
        if (Clean(typed.Amount) is { } amount)
            messages.Add($"You entered this amount: “{amount}”.");

        Show(line, Stored(line, DefaultFrom(line)), new Dictionary<string, string>(), messages);
        return Page();
    }

    private RowForm Stored(BudgetLine line, DateOnly from)
    {
        var version = line.IgnoringStop(from)!;
        var (every, unit) = BudgetForms.Every(version.Rhythm);
        return new RowForm
        {
            Line = line.Id, Amount = Input(version.Amount), Every = every, Unit = unit, From = Input(from),
            Seen = LastChange(),
        };
    }

    private long? _lastChange;

    private long LastChange() => _lastChange ??= store.Changes().Select(change => change.Id).DefaultIfEmpty().Max();

    private long? LastChanged(IEnumerable<long> ids, long seen)
    {
        var changes = store.Changes();
        return ids.Cast<long?>().FirstOrDefault(id => changes.Any(change => change.LineId == id && change.Id > seen));
    }

    private IReadOnlyList<HistoryEntry> History(long id) =>
        BudgetForms.History(store.Changes().Where(change => change.LineId == id), users, time);

    private DateOnly DefaultFrom(BudgetLine line)
    {
        var next = ChangeFrom(time);
        return line.Start is { } start && start > next ? start : next;
    }

    private IReadOnlyList<Offer> Offers(long id, DateOnly from) => LineOffers.For(_lines, id, from, _persons, _together);

    private string Names(IReadOnlyList<long> ids)
    {
        var lines = ids.Order().Select(id => _lines.Single(line => line.Id == id)).ToList();
        if (PartsOfOne(lines))
            return $"{lines[0].Name}, " +
                (lines.Count > 2 ? $"{lines.Count} parts" : And(lines.Select(line => line.Part!).ToList()));

        return lines.Count > 2 ? $"{lines.Count} lines" : And(lines.Select(Named).ToList());
    }

    private static bool PartsOfOne(IReadOnlyList<BudgetLine> lines) =>
        lines.Select(line => line.Name).Distinct().Count() == 1 && lines.All(line => line.Part is not null);

    private IReadOnlyList<NoticeRows> ChangedRows(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> after, DateOnly from)
    {
        var rows = new List<NoticeRows>();
        if (ids.Count > 2)
        {
            var lines = ids.Order().Select(id => _lines.Single(line => line.Id == id)).ToList();
            var parts = PartsOfOne(lines);
            rows.Add(new NoticeRows(
                lines.Select(line => new NoticeRow(parts ? line.Part! : Named(line), [])).ToList(),
                $"Which {lines.Count} {(parts ? "parts" : "lines")}"));
        }

        var next = ids.Order().Select(id => after.Single(line => line.Id == id))
            .Select(line => (Line: line, Date: line.NextChangeAfter(from)))
            .ToList();
        if (next.Select(pair => pair.Date).Distinct().Count() > 1)
        {
            var first = next.Min(pair => pair.Date)!.Value;
            var planned = next.Where(pair => pair.Date == first).Select(pair => Named(pair.Line)).ToList();
            if (planned.Count > 2)
                rows.Add(new NoticeRows(planned.Select(name => new NoticeRow(name, [])).ToList(), $"Planned for {planned.Count} lines"));
        }

        return rows;
    }

    private static string When(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> after, DateOnly from)
    {
        var next = ids.Order().Select(id => after.Single(line => line.Id == id))
            .Select(line => (Line: line, Date: line.NextChangeAfter(from)))
            .ToList();
        if (next.Select(pair => pair.Date).Distinct().ToList() is [var same])
            return From(from, same);

        var first = next.Min(pair => pair.Date)!.Value;
        var names = next.Where(pair => pair.Date == first).Select(pair => Named(pair.Line)).ToList();
        return $"{From(from, null)}. A planned change takes over on {Dutch.Date(first)} for "
            + (names.Count > 2 ? $"{names.Count} lines" : And(names));
    }

    private static string And(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    private TotalText Total(string owner, IReadOnlyList<BudgetLine> before, IReadOnlyList<BudgetLine> after, DateOnly date) =>
        ChangeNotice.TotalOf(owner, before, after, date, store.Incomes(), Book);

    public static UndoAction UndoOf(BudgetLine line, string? date, string[] open, IReadOnlyList<long> changes)
    {
        var groups = open.Append(line.Group).Distinct().ToList();
        return new UndoAction(Address(line.Owner, date, ("handler", "Undo")) + $"#regel-{line.Id}", changes, groups);
    }

    private RedirectResult Back(BudgetLine line, string[] open, string message)
    {
        var parameters = open.Append(line.Group).Distinct().Select(group => ("open", group)).Append(("melding", message));
        return Redirect(Address(line.Owner, _date, parameters.ToArray()) + $"#regel-{line.Id}");
    }

    private static string Address(string owner, string? date, params (string Name, string Value)[] more)
    {
        var parameters = more.Prepend(("van", owner));
        if (date is not null)
            parameters = parameters.Append(("datum", date));
        return "/budget?" + string.Join("&", parameters.Select(pair => $"{pair.Item1}={Uri.EscapeDataString(pair.Item2)}"));
    }

    private string UserId => CurrentUser.From(User)!.Id;

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "This budget line does not exist.",
    };
}
