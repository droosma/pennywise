using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

[ExpiredForm]
public sealed class IndexModel(BudgetStore store, Users users, ReserveReader reserves, SavedNotices notices, TimeProvider time,
    BalanceStore balances, PotUndos potUndos, TransactionStore transactions, AccountBalances counted,
    ExtraStore extra, ExtraReader expected) : PageModel
{
    public const string WithoutMonth = "month";

    private IReadOnlyList<BudgetLine> _lines = [];
    private IReadOnlyList<string> _persons = [];
    private IReadOnlyDictionary<(long, long), bool> _together = new Dictionary<(long, long), bool>();
    private Row? _opened;
    private string? _date;
    private DateOnly? _month;
    private ReserveBook? _book;
    private BillMonths? _months;
    private long _potSeen;
    private string? _focus;
    private TakenLine? _taken;
    private bool _without;

    private ReserveBook Book => _book ??= reserves.Read();

    private BillMonths Months => _months ??= new BillMonths(balances.DueMonths(), Book.Payments, Today);

    public bool Empty { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly Date { get; private set; }
    public string MonthQuery => _month is { } month ? $"&maand={BudgetForms.Input(month)}" : "";
    public string Owner { get; private set; } = BudgetView.Joint;
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public BudgetView View { get; private set; } = null!;
    public SavedFor? Saved { get; private set; }
    public AskedLines? Asked { get; private set; }
    public string? FullSaid { get; private set; }
    public List<string> Warnings { get; } = [];
    public object? Notice { get; private set; }
    public int Lines { get; private set; }
    public IReadOnlySet<long> Holding { get; private set; } = new HashSet<long>();
    public HashSet<string> OpenGroups { get; } = [];
    public IReadOnlySet<long> Calculated { get; private set; } = new HashSet<long>();
    public IReadOnlySet<long> Waiting { get; private set; } = new HashSet<long>();
    public bool Filtered => _without && Waiting.Count > 0 && (_opened is null || Waiting.Contains(_opened.Id));

    public void OnGet(string? datum, string? van, string? melding, string? fout, long? regel, string? bedrag,
        string? vanaf, string[] open, string? without, string? field)
    {
        _without = without == WithoutMonth;
        _focus = field;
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

    public IActionResult OnPost(string? datum, string? van, RowForm form, string? without)
    {
        _without = without == WithoutMonth;
        Load(datum, van);
        if (_lines.SingleOrDefault(other => other.Id == form.Line) is not { } line)
            return Missing();

        form = Sent(line, form);
        OpenGroups.UnionWith(form.Open);
        var errors = new Dictionary<string, string>();
        var (group, name) = ReadPlace(line, form, errors);
        var moved = (group, name) != (line.Group, line.Name);
        var amount = BudgetForms.Amount(form.Amount, errors);
        var rhythm = ReadRhythm(form.Every, form.Unit, errors);
        var from = BudgetForms.Date(form.From, "From", errors);
        var current = errors.ContainsKey("From") ? null : line.IgnoringStop(from);
        var newAmount = errors.ContainsKey("Amount") || errors.ContainsKey("Every") || current is null
            || (current.Amount, current.Rhythm) != (amount, rhythm);
        var ticked = newAmount ? form.Also.Where(id => id != line.Id).Distinct().ToList() : [];
        var whole = moved ? LineNames.Whole(_lines, line) : [];
        if (LastChanged(ticked.Prepend(line.Id).Concat(whole.Select(part => part.Id)), form.Seen) is { } changed)
            return Conflict(line, changed, form);

        if (newAmount && !errors.ContainsKey("From"))
        {
            if (from < line.Start)
                errors["From"] = $"The line starts on {Dutch.Date(line.Start.Value)}. Choose that date or a later one.";
            else if (from >= line.StoppedFrom)
                errors["From"] = $"The line stops on {Dutch.Date(line.StoppedFrom.Value)}. A new amount must start earlier.";
        }

        var offers = !newAmount || errors.ContainsKey("From") ? [] : Offers(line.Id, from);
        if (newAmount && !errors.ContainsKey("From"))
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

        var takesMonth = line.Kind == LineKind.Bill && !errors.ContainsKey("Every") && rhythm.Months > 1;
        var readable = !errors.ContainsKey("Amount") && !errors.ContainsKey("Every") && !errors.ContainsKey("From");
        var asSaved = newAmount && readable && from <= Today
            ? AmountUpdate.Apply([line], [new NewAmount(line.Id, new AmountVersion(amount, rhythm, from))]).Single()
            : line;
        var pot = ReadPot(line, form, takesMonth, errors, asSaved);
        if (errors.Count > 0)
        {
            Show(line, form, errors, []);
            return Page();
        }

        var version = new AmountVersion(amount, rhythm, from);
        if (pot is not null && form.PotSeen != _potSeen)
            return PotConflict(line);
        if (!newAmount && moved)
            return Move(line, whole, group, name, form, pot, datum, van);
        if (!newAmount)
            return pot is null ? Back(line, form.Open, notices.Add(ChangeNotice.Unchanged())) : SavePot(line, form, pot);

        var old = line.On(from)!;
        var ids = ticked.Prepend(line.Id).ToList();
        var leftOut = offers.Select(offer => offer.Line.Id).Where(id => form.Offered.Contains(id) && !ids.Contains(id)).ToList();
        IReadOnlyList<long> changes;
        try
        {
            changes = store.ChangeAmounts(ids, leftOut, version, UserId, form.Seen, Renames(whole, group, name));
        }
        catch (ChangedMeanwhileException exception)
        {
            Load(datum, van);
            return Conflict(line, exception.LineId ?? line.Id, form);
        }

        var (saved, missed) = TrySave(pot, form.PotSeen);
        var after = store.Lines();
        var now = after.Single(other => other.Id == line.Id);
        var other = Dutch.OtherReading(form.Amount!) is { } reading && reading != amount
            ? new NoticeLink($"I meant {Dutch.Euro(reading)}", Address(line.Owner, null,
                ("regel", $"{line.Id}"), ("bedrag", Input(reading)), ("vanaf", Input(from))) + $"#regel-{line.Id}")
            : null;
        var notice = new ChangeNotice($"Saved: {Names(ids, after)}", AmountText.Of(old), AmountText.Of(version),
            When(ids, after, from), Total(line.Owner, _lines, after, from),
            ChangeNotice.See(line.Owner, from), other,
            UndoOf(now, _date, [.. form.Open, line.Group], changes, saved is null ? null : potUndos.Add(saved)))
        {
            Also = string.Join(" ", new[]
                {
                    moved ? MovedText(line, group, name) : "",
                    saved is null ? missed : PotFields.Said(saved, id => after.Single(other => other.Id == id),
                        (id, start) => Book.ThereAfter(after.Single(other => other.Id == id), start)),
                }.Where(text => text.Length > 0)),
            Rows = ChangedRows(ids, after, from),
        };
        return Back(now, [.. form.Open, line.Group], notices.Add(notice));
    }

    private IActionResult Move(BudgetLine line, IReadOnlyList<BudgetLine> whole, string group, string name, RowForm form,
        PotSettings? pot, string? datum, string? van)
    {
        IReadOnlyList<long> changes;
        try
        {
            changes = store.ChangeAmounts([], [], null, UserId, form.Seen, Renames(whole, group, name));
        }
        catch (ChangedMeanwhileException exception)
        {
            Load(datum, van);
            return Conflict(line, exception.LineId ?? line.Id, form);
        }

        var (saved, missed) = TrySave(pot, form.PotSeen);
        var after = store.Lines();
        var now = after.Single(other => other.Id == line.Id);
        string[] open = [.. form.Open, line.Group];
        var notice = new ChangeNotice(MovedText(line, group, name), null, null, "", null, null, null,
            UndoOf(now, _date, open, changes, saved is null ? null : potUndos.Add(saved)))
        {
            Also = saved is null ? missed : PotFields.Said(saved, id => after.Single(other => other.Id == id),
                        (id, start) => Book.ThereAfter(after.Single(other => other.Id == id), start)),
        };
        return Back(now, open, notices.Add(notice));
    }

    private RowForm Sent(BudgetLine line, RowForm form)
    {
        if (!form.Dragged)
            return form;

        var stored = Stored(line, DefaultFrom(line));
        (stored.Group, stored.Seen, stored.Open) = (form.Group, form.Seen, form.Open);
        return stored;
    }

    private (PotChange? Saved, string Missed) TrySave(PotSettings? pot, long seen)
    {
        try
        {
            return (pot is null ? null : balances.Save(pot, seen), "");
        }
        catch (ChangedMeanwhileException)
        {
            return (null, "The month and the set aside amount were changed meanwhile and are not saved.");
        }
    }

    private static List<NewName> Renames(IReadOnlyList<BudgetLine> whole, string group, string name) =>
        whole.Select(part => new NewName(part.Id, group, name)).ToList();

    private static string MovedText(BudgetLine before, string group, string name) =>
        name == before.Name ? $"{name} is now in {group}."
        : group == before.Group ? $"{before.Name} is now called {name}."
        : $"{before.Name} is now called {name}, in {group}.";

    private (string Group, string Name) ReadPlace(BudgetLine line, RowForm form, Dictionary<string, string> errors)
    {
        var name = form.Name is null || form.Name == line.Name ? line.Name : Clean(form.Name) ?? "";
        if (name.Length == 0)
            errors["Name"] = "Enter a name.";
        else if (name != line.Name)
            Length(name, "Name", NameLength, errors);

        var group = line.Group;
        if (form.Group == RowForm.AddGroup)
        {
            if (Clean(form.NewGroup) is { } added)
            {
                Length(added, "NewGroup", NameLength, errors);
                group = added;
            }
            else
                errors["NewGroup"] = "Enter a name for the group.";
        }
        else if (Clean(form.Group) is not null && form.Group != line.Group)
            group = Clean(form.Group)!;

        if ((group, name) == (line.Group, line.Name) || errors.ContainsKey("Name") || errors.ContainsKey("NewGroup"))
            return (group, name);

        var whole = LineNames.Whole(_lines, line);
        var others = _lines.Where(other => whole.All(part => part.Id != other.Id)).ToList();
        var place = LineNames.Place(others,
            whole.Select(part => part with { Group = group, Name = name }).ToList(), Today, wholeName: true);
        (group, name) = (group == line.Group ? group : place.Group, name == line.Name ? name : place.Name);
        if ((group, name) != (line.Group, line.Name) && place.Taken is { } taken)
            _taken = Refuse(errors, "Name", taken, taken.Name, "Choose another name or group.");

        return (group, name);
    }

    public IActionResult OnPostPot(string? datum, string? van, RowForm form, string? without)
    {
        _without = without == WithoutMonth;
        Load(datum, van);
        if (_lines.SingleOrDefault(other => other.Id == form.Line) is not { } line)
            return Missing();

        form = Sent(line, form);
        OpenGroups.UnionWith(form.Open);
        var errors = new Dictionary<string, string>();
        var (group, name) = ReadPlace(line, form, errors);
        var moved = (group, name) != (line.Group, line.Name);
        var whole = moved ? LineNames.Whole(_lines, line) : [];
        if (moved && LastChanged(whole.Select(part => part.Id), form.Seen) is { } changed)
            return Conflict(line, changed, form);
        if (!moved && form.PotSeen != _potSeen)
            return PotConflict(line);

        var pot = ReadPot(line, form, Float.NeedsDueMonth(line, Today), errors, line);
        if (errors.Count > 0)
        {
            var from = DefaultFrom(line);
            var shown = Stored(line, from);
            (shown.Month, shown.SetAside, shown.Confirmed) = (form.Month, form.SetAside, form.Confirmed);
            (shown.Name, shown.Group, shown.NewGroup) = (form.Name ?? line.Name, form.Group ?? line.Group, form.NewGroup);
            Show(line, shown, errors, []);
            return Page();
        }

        if (pot is not null && form.PotSeen != _potSeen)
            return PotConflict(line);
        if (moved)
            return Move(line, whole, group, name, form, pot, datum, van);
        if (pot is null)
            return Back(line, form.Open, notices.Add(ChangeNotice.Unchanged()));

        return SavePot(line, form, pot);
    }

    public IActionResult OnPostUndo(string? datum, string? van, long[] change, string[] open, string? pot, string? without)
    {
        _without = without == WithoutMonth;
        Load(datum, van);
        OpenGroups.UnionWith(open);
        PotChange? potChange = null;
        if (pot is not null)
        {
            potChange = potUndos.Find(pot);
            var potLine = potChange?.DueMonths.Keys.Concat(potChange.ReserveStarts.Keys)
                .Select(id => _lines.SingleOrDefault(other => other.Id == id))
                .FirstOrDefault();
            if (potChange is null || potLine is null || !balances.Stands(potChange))
            {
                return NothingUndone();
            }

            if (change.Length == 0)
            {
                if (!PotFields.TryRevert(balances, potChange))
                    return NothingUndone();
                potUndos.Remove(pot);
                return Back(potLine, open, notices.Add(new ChangeNotice(
                    $"Undone: {Named(potLine)}", null, null, "", null, null, null)));
            }
        }

        var made = store.Changes().Where(entry => change.Contains(entry.Id)).ToList();
        var ids = made.Select(entry => entry.LineId).OfType<long>().Distinct().ToList();
        if (ids.Count == 0 || made.Count != change.Length
            || made.Any(entry => entry.Kind is not (ChangeKind.AmountChanged or ChangeKind.LineRenamed) || entry.Old is null))
            return BadRequest();

        var renames = made.Where(entry => entry.Kind == ChangeKind.LineRenamed).ToList();
        var amounts = made.Where(entry => entry.Kind == ChangeKind.AmountChanged).ToList();
        var others = _lines.Where(other => renames.All(entry => entry.LineId != other.Id)).ToList();
        foreach (var entry in renames)
        {
            var back = entry.Old!;
            var earlier = _lines.Single(other => other.Id == entry.LineId) with { Group = back.Group!, Name = back.Name! };
            if (LineNames.Place(others, [earlier], Today, wholeName: true, since: Today).Taken is not null)
            {
                Notice = Host.Notice.Refused([$"Another line called {back.Name} is in {back.Group} now. Nothing is undone."]);
                return Page();
            }
        }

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

        var after = store.Lines();
        var restored = after.Single(other => other.Id == line.Id);
        var moveBack = renames.Count == 0 ? "" : MovedText(line, restored.Group, restored.Name);
        string[] shown = [.. open, line.Group];
        var kept = "";
        if (potChange is not null)
        {
            if (PotFields.TryRevert(balances, potChange))
            {
                potUndos.Remove(pot!);
                kept = amounts.Count > 0
                    ? "The next Undo brings back only the amount, not the month or the set aside amount."
                    : "The next Undo does not bring back the month or the set aside amount.";
            }
            else
                kept = "The month and the set aside amount were changed meanwhile and are not undone.";
        }

        if (amounts.Count == 0)
        {
            return Back(restored, shown, notices.Add(new ChangeNotice(
                $"Undone: {moveBack}", null, null, "", null, null, null, UndoOf(restored, _date, shown, changes))
            {
                Also = kept,
            }));
        }

        ids = amounts.Select(entry => entry.LineId!.Value).Distinct().ToList();
        var (old, now) = (amounts[0].Old!, amounts[0].New!);
        var from = now.From!.Value;
        var notice = new ChangeNotice($"Undone: {Names(ids, after)}",
            new AmountText(now.Amount!.Value, Dutch.Rhythm(now.Rhythm!.Value)),
            new AmountText(old.Amount!.Value, Dutch.Rhythm(old.Rhythm!.Value)),
            When(ids, after, from), Total(line.Owner, _lines, after, from), ChangeNotice.See(line.Owner, from), null,
            UndoOf(restored, _date, shown, changes))
        {
            Also = string.Join(" ", new[] { moveBack, kept }.Where(text => text.Length > 0)),
            Rows = ChangedRows(ids, after, from),
        };
        return Back(restored, shown, notices.Add(notice));
    }

    private PageResult NothingUndone()
    {
        Notice = Host.Notice.Refused(["This was changed after that save, or the page is too old. Nothing is undone."]);
        return Page();
    }

    public Row Row(long id)
    {
        if (_opened?.Id == id)
            return _opened;

        var line = _lines.Single(other => other.Id == id);
        var from = DefaultFrom(line);
        var form = Stored(line, from);
        return Filled(line, form, Offers(id, from), new Dictionary<string, string>(), [], false);
    }

    public BillMonth? Month(long id) => Months.Of(_lines.Single(line => line.Id == id));

    public string Action(long id) => Kept(Address(Owner, _date)) + $"#regel-{id}";

    public string PotAction(long id) => Kept(Address(Owner, _date, ("handler", "Pot"))) + $"#regel-{id}";

    public long PotSeen => _potSeen;

    public string NameOf(long id) => BudgetForms.Named(_lines.Single(line => line.Id == id));

    public string WithoutLink => Filtered
        ? Address(Owner, _date) + MonthQuery
        : Address(Owner, _date, ("without", WithoutMonth)) + MonthQuery;

    public static string RowLink(BudgetLine line, bool setAside) => setAside
        ? Address(line.Owner, null, ("regel", $"{line.Id}"), ("field", "setaside")) + $"#regel-{line.Id}"
        : Address(line.Owner, null, ("open", line.Group)) + $"#regel-{line.Id}";

    private string Kept(string address) => (_without ? $"{address}&without={WithoutMonth}" : address) + MonthQuery;

    private BudgetLine Line(long id) => _lines.Single(line => line.Id == id);

    private Row Filled(BudgetLine line, RowForm form, IReadOnlyList<Offer> offers, IReadOnlyDictionary<string, string> errors,
        IReadOnlyList<string> messages, bool open) =>
        new(line.Id, form, offers, errors, messages, open, Date, Calculated.Contains(line.Id), Months.Of(line),
            PotFields.TakesSetAside(line, Today) ? Book.SetAsideOf(line, Today) : null, open ? _focus : null)
        {
            Taken = _taken,
            Groups = LineNames.Groups(_lines, line.Owner, Date < Today ? Date : Today) is var groups && groups.Contains(line.Group)
                ? groups
                : [.. groups, line.Group],
            Parts = LineNames.Whole(_lines, line).Count(part => part.On(Date) is not null),
        };

    private PotSettings? ReadPot(BudgetLine line, RowForm form, bool takesMonth, Dictionary<string, string> errors,
        BudgetLine asSaved)
    {
        var months = new Dictionary<long, int?>();
        if (PotFields.MonthChanged(form.Month, form.OpenedMonth))
        {
            var month = PotFields.Month(form.Month, errors);
            if (!errors.ContainsKey("Month"))
            {
                if (month is not null && !takesMonth && !errors.ContainsKey("Every"))
                    errors["Month"] = PotFields.MonthRefused;
                else
                    months[line.Id] = month;
            }
        }

        var starts = new Dictionary<long, ReserveStart>();
        if (PotFields.TakesSetAside(line, Today)
            && PotFields.Start(form.SetAside, form.OpenedSetAside, form.Confirmed,
                Book.SetAsideOf(line, Today) with { FullYear = Reserves.FullYear(asSaved, Today) }, Today, errors) is { } start)
            starts[line.Id] = start with { Amount = Book.StartFor(asSaved, start.Amount, Today) };

        return months.Count == 0 && starts.Count == 0 ? null : new PotSettings(null, starts, months);
    }

    private IActionResult SavePot(BudgetLine line, RowForm form, PotSettings pot)
    {
        PotChange saved;
        try
        {
            saved = balances.Save(pot, form.PotSeen);
        }
        catch (ChangedMeanwhileException)
        {
            return PotConflict(line);
        }

        var notice = new ChangeNotice($"Saved: {Named(line)}", null, null, PotFields.Said(saved, Line, (id, start) => Book.ThereAfter(Line(id), start)), null, null, null,
            UndoOf(line, _date, form.Open, [], potUndos.Add(saved)));
        return Back(line, form.Open, notices.Add(notice));
    }

    private PageResult PotConflict(BudgetLine line)
    {
        ModelState.Clear();
        _potSeen = balances.Revision;
        _book = null;
        _months = null;
        Show(line, Stored(line, DefaultFrom(line)), new Dictionary<string, string>(),
        [
            "A month or a set aside amount was changed while you were busy. Nothing is saved.",
            "You now see what is saved. Enter your change again.",
        ]);
        return Page();
    }

    public static string Label(string owner) => owner == BudgetView.Joint ? "Joint" : owner;

    private void Load(string? datum, string? van)
    {
        Warnings.Clear();
        _lines = store.Lines();
        _persons = users.Persons();
        _together = store.ChangedTogether();
        var incomes = store.Incomes();
        Empty = _lines.Count == 0;
        Owners = BudgetView.Owners(_lines, incomes, _persons);
        Today = BudgetForms.Today(time);
        Date = Today;

        if (!string.IsNullOrEmpty(datum))
        {
            if (DateOnly.TryParseExact(datum, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                (Date, _date) = (date, datum);
            else
                Warnings.Add($"That date is not right: “{datum}”. You see the budget of today.");
        }

        var asked = Request.Query["maand"].ToString();
        _month = null;
        if (asked.Length > 0)
        {
            if (DateOnly.TryParseExact(asked, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
                && month is { Day: 1, Year: >= 2000 and <= 2999 })
                _month = month;
            else
                Warnings.Add($"That month is not right: “{asked}”. You see the month of the date.");
        }

        if (!string.IsNullOrEmpty(van))
        {
            if (Owners.Contains(van))
                Owner = van;
            else
                Warnings.Add($"There is no budget of “{van}”. You see the joint budget.");
        }

        _potSeen = balances.Revision;
        View = BudgetView.Of(_lines, incomes, Owner, Date, Book.Added(_lines, Date, _month), _persons);
        Holding = Book.Holding(_lines, Date, _month);
        var calculated = new HashSet<long>(store.CalculatedLines(Date));
        calculated.UnionWith(store.CalculatedLines(DateOnly.MaxValue));
        Calculated = calculated;
        var added = Book.Added(_lines, Date, _month);
        FullSaid = SaidOfFull(added);
        var unanswered = AskedOfOwner();
        Asked = unanswered.Count == 0 ? null : new AskedLines(Owner, LastChange(),
            unanswered.Select(line => new AskedLine(line.Id, line.Title, line.On(Date)!, nameof(LineKind.Keep), Known(line), null,
                line.Kind == LineKind.Saving)).ToList());
        Saved = SavedForOwner(unanswered.Select(line => line.Id).ToHashSet());
        Lines = _lines.Count(line => line.Owner == Owner && line.On(Date) is not null);
        Waiting = _lines.Where(line => line.Owner == Owner && line.On(Date) is not null && Months.Of(line)?.Asks == true)
            .Select(line => line.Id)
            .ToHashSet();
    }

    private List<BudgetLine> AskedOfOwner()
    {
        if (Owner == BudgetView.Joint)
            return [];

        var waiting = store.ToAsk();
        return _lines
            .Where(line => waiting.Contains(line.Id) && line.Owner == Owner && !line.ThroughJoint
                && line.Kind != LineKind.Refund && line.On(Date) is not null)
            .OrderBy(line => line.Group, StringComparer.Ordinal)
            .ThenBy(line => line.Title, StringComparer.Ordinal)
            .ToList();
    }

    private string? Known(BudgetLine line)
    {
        if (!Book.Starts.TryGetValue(line.Id, out var known))
            return null;

        return Input(line.SavesUp ? Math.Floor(Book.StateOf(line, Today).Balance * 100) / 100 : known.Amount);
    }

    private string? SaidOfFull(IReadOnlyDictionary<long, decimal> added)
    {
        var states = Book.On(_lines, Date);
        var full = _lines
            .Where(line => line.Owner == Owner && line.Kind == LineKind.Reserve && line.On(Date) is not null
                && added.TryGetValue(line.Id, out var counted) && counted == 0m && line.PerMonth(Date) > 0m
                && states.TryGetValue(line.Id, out var state) && state.FullOn is not null)
            .ToList();
        if (full.Count == 0)
            return null;

        var less = full.Sum(line => line.PerMonth(Date));
        var who = full.Count <= 2 ? And(full.Select(line => line.Title).ToList()) : $"{full.Count} lines";
        return $"{Dutch.Euro(less)} less per month now: {who} {(full.Count == 1 ? "has" : "have")} enough and {(full.Count == 1 ? "stops" : "stop")} saving.";
    }

    public IActionResult OnPostAnswers(string? van, List<AnswerForm> answers, long seen)
    {
        Load(null, van);
        var waiting = AskedOfOwner();
        if (Owner != van || waiting.Count == 0)
            return BadRequest();

        var errors = false;
        var given = new List<LineAnswer>();
        var shown = new List<AskedLine>();
        foreach (var line in waiting)
        {
            var answer = answers.FirstOrDefault(answer => answer.Line == line.Id);
            if (answer is null)
                continue;

            string? error = null;
            ReserveStart? there = null;
            var saving = line.Kind == LineKind.Saving;
            if (!Enum.TryParse<LineKind>(answer.Kind, out var kind)
                || !(kind is LineKind.Keep or LineKind.Reserve or LineKind.Bill || (saving && kind == LineKind.Saving)))
                error = "Choose an answer from the list.";
            else if (kind is LineKind.Keep or LineKind.Reserve)
            {
                var wrong = new Dictionary<string, string>();
                var amount = Clean(answer.There) is null ? 0m : BudgetForms.Amount(answer.There, wrong, "There");
                var goal = Reserves.FullYear(line, Today);
                var unchanged = Clean(answer.There) is not null && Clean(answer.There) == Known(line);
                if (kind == LineKind.Reserve && amount > goal && !unchanged)
                    wrong["There"] = PotFields.TooMuch(goal, BudgetLine.LongerThanAYear(line.On(Date)!.Rhythm));
                error = wrong.GetValueOrDefault("There");
                there = new ReserveStart(Today, Book.StartFor(line with { Kind = kind }, amount, Today));
            }

            errors |= error is not null;
            given.Add(new LineAnswer(line.Id, kind, there));
            shown.Add(new AskedLine(line.Id, line.Title, line.On(Date)!, answer.Kind ?? "", answer.There, error, saving));
        }

        if (errors)
        {
            Asked = new AskedLines(Owner, seen, shown);
            Notice = Host.Notice.Refused(["Nothing is saved. Look at the fields with a message."]);
            return Page();
        }

        try
        {
            store.Answer(given, UserId, seen);
        }
        catch (ChangedMeanwhileException)
        {
            Notice = Host.Notice.Refused(
                ["A line was changed while you were busy. Nothing is saved.", "Enter your answers again."]);
            return Page();
        }

        var message = notices.Add(new Notice([$"Saved: {BudgetForms.Count(given.Count, "line")}."]));
        return Redirect(Address(Owner, null, ("melding", message)));
    }

    private SavedFor? SavedForOwner(IReadOnlySet<long> asked)
    {
        var lines = SavedFor.LinesOf(_lines, Owner, Date, Book.On(_lines, Date), Book.Added(_lines, Date, _month), Book.Months)
            .Where(line => !asked.Contains(line.Id))
            .ToList();
        return lines.Count == 0 ? null : new SavedFor(lines, Owner == BudgetView.Joint ? null : MoneyOf(Owner, lines))
        {
            Owner = Owner,
            Seen = Date == Today ? extra.Revision : null,
        };
    }

    private SavedMoney MoneyOf(string owner, IReadOnlyList<SavedLine> lines)
    {
        var own = transactions.Accounts().Where(account => account.Owner == owner).ToList();
        var chosen = own.SingleOrDefault(account => account.Id == balances.SavedIn(owner));
        var leaving = expected.Transfers()
            .Where(transfer => transfer.Transfer.Pending && transfer.Transfer.FromAccountId == chosen?.Id)
            .ToList();
        return new SavedMoney(owner, own.Select(account => new SavedAccount(account.Id, account.Name)).ToList(),
            chosen is null ? null : new SavedAccount(chosen.Id, chosen.Name),
            lines.Where(line => !line.ThroughJoint).Sum(line => line.There) + leaving.Sum(transfer => transfer.Transfer.Amount),
            chosen is null ? null : counted.On(chosen, Book.Payments, Date)?.Amount, leaving);
    }

    public IActionResult OnPostSavedIn(string? van, long? account)
    {
        Load(null, van);
        if (Owner == BudgetView.Joint || Owner != van)
            return BadRequest();

        if (account is not null && !transactions.Accounts().Any(own => own.Id == account && own.Owner == Owner))
        {
            Notice = Host.Notice.Refused(["Choose an account from the list. Nothing is saved."]);
            return Page();
        }

        balances.SetSavedIn(Owner, account);
        return Redirect(Address(Owner, null) + "#savedfor");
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
        _opened = Filled(line, form, offers, errors, messages, true);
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
        var month = Months.Of(line)?.Typed?.ToString(CultureInfo.InvariantCulture);
        var held = PotFields.TakesSetAside(line, Today) ? Input(Book.SetAsideOf(line, Today).Held) : null;
        return new RowForm
        {
            Line = line.Id, Name = line.Name, Group = line.Group, Amount = Input(version.Amount), Every = every, Unit = unit, From = Input(from),
            Seen = LastChange(), Month = month, OpenedMonth = month, SetAside = held, OpenedSetAside = held,
            PotSeen = _potSeen,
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

    private string Names(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> named)
    {
        var lines = ids.Order().Select(id => named.Single(line => line.Id == id)).ToList();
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

    public static UndoAction UndoOf(BudgetLine line, string? date, string[] open, IReadOnlyList<long> changes,
        string? pot = null)
    {
        var groups = open.Append(line.Group).Distinct().ToList();
        var parameters = new List<(string, string)> { ("handler", "Undo") };
        if (pot is not null)
            parameters.Add(("pot", pot));
        return new UndoAction(Address(line.Owner, date, [.. parameters]) + $"#regel-{line.Id}", changes, groups);
    }

    private RedirectResult Back(BudgetLine line, string[] open, string message)
    {
        var parameters = open.Append(line.Group).Distinct().Select(group => ("open", group)).Append(("melding", message));
        return Redirect(Kept(Address(line.Owner, _date, parameters.ToArray())) + $"#regel-{line.Id}");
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
