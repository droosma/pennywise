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
    public bool ThroughJoint { get; set; }
    public string? From { get; set; }
    public string? Note { get; set; }
    public string? StopFrom { get; set; }
    public string? StopNote { get; set; }
    public string? CorrectNote { get; set; }
    public string? Confirmed { get; set; }
    public string? Back { get; set; }
    public string? Month { get; set; }
    public string? There { get; set; }
    public string? Carried { get; set; }
    public long Seen { get; set; }
    public long PotSeen { get; set; }
}

[ExpiredForm]
public sealed class LineModel(
    BudgetStore store, Users users, ReserveReader reserves, SavedNotices notices,
    TransactionStore transactions, RuleStore rules, BankNames names, BalanceStore balances, TimeProvider time, Ticking ticking,
    ExtraStore extra) : PageModel
{
    private const int Newest = 20;

    private PaymentRows? _rows;
    private long? _open;
    private Notice? _paymentNotice;
    private string? _melding;
    private ReserveBook? _book;
    private IReadOnlyList<BudgetLine> _lines = [];

    private ReserveBook Book => _book ??= reserves.Read();

    public BudgetLine? Line { get; private set; }
    public SetAside? Held { get; private set; }
    public ReserveState? Saved { get; private set; }
    public LineExtra? Extra { get; private set; }
    public PaymentRows? Rows => Line is null ? null : _rows ??= PaymentsOf(Line.Id);
    public LineCosts? Costs { get; private set; }
    public PageMessage? PaidThrough { get; private set; }
    public LineForm Form { get; private set; } = new();
    public Dictionary<string, string> Errors { get; } = [];
    public object? Notice { get; private set; }
    public TakenLine? Taken { get; private set; }
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public IReadOnlyList<string> Groups { get; private set; } = [];
    public IReadOnlyList<HistoryEntry> History { get; private set; } = [];
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public IReadOnlyList<BudgetLine> Lines => _lines;
    public string? AskOwner { get; private set; }
    public int Payments { get; private set; }
    public string? Unfollowed => Line is { } line && store.LastCalculationOf(line.Id) is Core.Calculation
        && store.TypedSince(line.Id) is { } typed
            ? NoLongerFollows(typed, Today(time))
            : null;

    public static string KindLabel(LineKind kind) => kind switch
    {
        LineKind.Bill => "It is a bill",
        LineKind.Reserve => "Stop saving",
        LineKind.Keep => "Keep saving",
        LineKind.Saving => "Saving",
        LineKind.Refund => "Refund",
        _ => kind.ToString(),
    };

    public IActionResult OnGet(long? id, string? melding, string? fout, string? bedrag, string? vanaf,
        string? groep, string? van, long? rij)
    {
        if (!Load(id))
            return Missing();

        Notice = fout == "verlopen" ? Host.Notice.Expired : (object?)notices.FindChange(melding) ?? notices.Find(melding);
        (_open, _melding) = (rij, melding);
        _paymentNotice = rij is null ? null : notices.Find(melding);
        Notice = Rows?.Ticks?.Draft?.Notice ?? Notice;
        Form = Stored(DateOnly.TryParseExact(vanaf, DateFormat, out var at) ? at : null);
        if (Line is not null && Dutch.TryAmount(bedrag ?? "", out var amount))
            Form.Amount = Input(amount);
        if (Line is null && Clean(groep) is { } group)
        {
            (Form.Group, Form.Back) = (group, "budget");
            Form.Owner = van is not null && Owners.Contains(van) ? van : Form.Owner;
        }

        return Page();
    }

    private PaymentRows PaymentsOf(long lineId)
    {
        var words = new PlacementWords(_lines, transactions.Accounts(), AccountForm.Owners(users), names.Read());
        var list = PaymentList.Of(Book.Payments, new PaymentFilter(lineId), words.Naming, _lines);
        var shown = list.Rows.Where((row, index) => index < Newest || row.Payment.Id == _open).ToList();
        return new PaymentRows(
            words, list, shown, rules.All().ToDictionary(rule => rule.Id), Names(users), $"/budget/regel/{lineId}",
            store.Calendar())
        {
            HiddenLine = lineId,
            Members = PaymentRows.MembersOf(Book.Payments),
            Open = _open,
            Notice = _paymentNotice,
            Ticks = ticking.Bar(shown.Select(row => row.Payment).ToList(), $"/budget/regel/{lineId}", _melding),
        };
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
        LinePlace? place = null;
        if (!Errors.ContainsKey("StopFrom"))
        {
            if (from < line.Start)
                Errors["StopFrom"] = $"The line starts on {Dutch.Date(line.Start.Value)}. Choose that date or a later one.";
            else if (from == line.StoppedFrom)
                Errors["StopFrom"] = "The line already stops on that date.";
            else if (from > line.StoppedFrom)
            {
                place = LineNames.Place(Others(line), [line with { StoppedFrom = from }], Today(time),
                    since: line.StoppedFrom, stored: line);
                if (place.Taken is { } taken)
                    Taken = Refuse(Errors, "StopFrom", taken, BudgetForms.Named(taken), "Choose an earlier date.");
            }
        }

        if (Errors.Count > 0)
            return Page();

        try
        {
            store.StopLine(line.Id, from, UserId, Clean(form.StopNote), form.Seen, from > Today(time) ? place : null);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            return Conflict(form);
        }

        return Stopped(line, from);
    }

    public IActionResult OnPostKeep(long? id, LineForm form)
    {
        if (!Load(id) || Line is not { } line)
            return Missing();

        if (form.Seen != Seen(line.Id))
            return Conflict(form);

        if (line.StoppedFrom is null)
            return BadRequest();

        long change;
        try
        {
            change = store.KeepLine(line.Id, Today(time), UserId, form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            return Conflict(form);
        }
        catch (LineTakenException exception)
        {
            var taken = exception.Line;
            Form = Stored();
            Notice = Host.Notice.Refused(
                [$"{Named(taken.Name, taken.Part)} in the group {taken.Group} ({IndexModel.Label(taken.Owner)}) " +
                    "has taken the place of this line.", "This line stays stopped. Nothing is saved."],
                new NoticeLink("See that line", $"/budget/regel/{taken.Id}"));
            return Page();
        }

        return Kept(line, change);
    }

    public IActionResult OnPostStopAgain(long? id, long change)
    {
        if (!Load(id) || Line is not { } line)
            return Missing();

        if (!_changes.Any(entry => entry.Id == change && entry.LineId == line.Id && entry.Kind == ChangeKind.LineKept))
            return BadRequest();

        try
        {
            store.StopAgain(change, UserId);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            Form = Stored();
            Notice = Host.Notice.Refused([
                $"{History[0].Who} changed this line after this save. Nothing is undone.",
                $"{History[0].What}.",
            ]);
            return Page();
        }

        var stop = _changes.Single(entry => entry.Id == change).Old!.From!.Value;
        return Stopped(line, stop, "Undone");
    }

    public IActionResult OnPostCorrect(long? id, LineForm form)
    {
        if (!Load(id) || Line is not { } line)
            return Missing();

        if (form.Seen != Seen(line.Id))
            return Conflict(form);

        Form = Stored();
        Form.Kind = form.Kind;
        Form.Owner = form.Owner;
        Form.NewOwner = form.NewOwner;
        Form.CorrectNote = form.CorrectNote;
        var typed = Request.Form.ContainsKey("There") && Clean(form.There) != Clean(form.Carried);
        Form.Carried = form.Carried;
        Form.There = Request.Form.ContainsKey("There") ? form.There ?? "" : Form.There;
        var kind = ReadKind(form.Kind);
        var owner = ReadOwner(form);
        Length(form.CorrectNote, "CorrectNote", NoteLength, Errors);
        LinePlace? place = null;
        if (owner != line.Owner && !Errors.ContainsKey("Owner"))
        {
            place = LineNames.Place(Others(line), [line with { Owner = owner }], Today(time));
            if (place.Taken is { } taken)
                Taken = Refuse(Errors, "Owner", taken, BudgetForms.Named(taken), "Choose another owner.");
        }

        var there = Errors.ContainsKey("Kind") || (kind == line.Kind && !typed)
            ? null
            : There(line with { Kind = kind }, CarriedOver(line), Form.There);
        if (Errors.Count > 0)
            return Page();

        if (kind == line.Kind && owner == line.Owner && there is { } corrected)
        {
            if (SaveThere(line.Id, corrected, form.PotSeen).Length > 0)
            {
                Form = Stored();
                Notice = Host.Notice.Refused(
                    ["A month or a set aside amount was changed while you were busy. Nothing is saved.", "Enter your change again."]);
                return Page();
            }

            List<string> said = ["Saved."];
            if (Clean(form.CorrectNote) is not null)
                said.Add("The note is not kept.");
            return Redirected(line.Id, new Notice(said));
        }

        if (kind == line.Kind && owner == line.Owner)
        {
            var nothing = new List<string> { "Nothing changed, so nothing is saved." };
            if (Clean(form.CorrectNote) is not null)
                nothing.Add("The note is not kept.");
            Notice = Host.Notice.Refused(nothing);
            return Page();
        }

        if (owner != line.Owner && form.Confirmed != owner)
        {
            Payments = Book.Payments.Count(payment => payment.Parts.Any(part => part.LineId == line.Id));
            if (Payments > 0)
            {
                AskOwner = owner;
                return Page();
            }
        }

        var potSeen = balances.Revision;
        try
        {
            store.CorrectLine(line.Id, owner, kind, UserId, Clean(form.CorrectNote), form.Seen, place);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            return Conflict(form);
        }

        var missed = there is { } amount ? SaveThere(line.Id, amount, potSeen) : "";
        return Corrected(line, owner, kind, missed);
    }

    private decimal? CarriedOver(BudgetLine line) =>
        line.SavesUp ? Math.Floor(Book.StateOf(line, Today(time)).Balance * 100) / 100 : null;

    private decimal? There(BudgetLine line, decimal? carried, string? typed)
    {
        if (!line.SavesUp)
            return null;

        var today = Today(time);
        var amount = Clean(typed) is null ? 0m : BudgetForms.Amount(typed, Errors, "There", canBeBelowZero: true);
        if (Errors.ContainsKey("There"))
            return null;

        if (amount == carried)
            return Book.StartFor(line, Math.Max(0m, amount), today);

        if (amount < 0)
        {
            Errors["There"] = "An amount cannot be below zero.";
            return null;
        }

        var goal = Reserves.FullYear(line, today);
        if (line.Kind == LineKind.Reserve && amount > goal)
            Errors["There"] = PotFields.TooMuch(goal, BudgetLine.LongerThanAYear(line.Versions[^1].Rhythm));

        return Book.StartFor(line, amount, today);
    }

    private string SaveThere(long id, decimal amount, long potSeen, int? month = null)
    {
        var starts = new Dictionary<long, ReserveStart> { [id] = new(Today(time), amount) };
        var months = month is null ? [] : new Dictionary<long, int?> { [id] = month };
        try
        {
            balances.Save(new PotSettings(null, starts, months), potSeen);
            _book = null;
            return "";
        }
        catch (ChangedMeanwhileException)
        {
            return "What is there now is not saved: a month or a set aside amount was changed meanwhile. Enter it in the row.";
        }
    }

    private IActionResult Corrected(BudgetLine before, string owner, LineKind kind, string missed)
    {
        var date = DefaultFrom(before);
        var after = store.Lines();
        var earlier = after.Select(line => line.Id == before.Id ? before : line).ToList();
        var incomes = store.Incomes();
        var totals = new[] { before.Owner, owner }.Distinct()
            .Select(whose =>
            {
                var total = BudgetView.Of(after, incomes, whose, date, Book.Added(after, date)).All.Total.PerMonth;
                var old = BudgetView.Of(earlier, incomes, whose, date, Book.Added(earlier, date)).All.Total.PerMonth;
                return (Whose: whose, Total: total, Difference: total - old);
            })
            .Where(total => total.Difference != 0)
            .Select(total => new NoticeRow(
                IndexModel.Label(total.Whose), [Dutch.Euro(total.Total), Dutch.Change(total.Difference)]))
            .ToList();

        var correction = Correction(
            new ChangeValue(Owner: before.Owner, Kind: before.Kind),
            new ChangeValue(Owner: owner == before.Owner ? null : owner, Kind: kind == before.Kind ? null : kind));
        var text = new List<string> { "Saved.", $"{correction}, also for the past." };
        if (missed.Length > 0)
            text.Add(missed);

        return Redirected(before.Id, new Notice(text, new NoticeLink(
            $"See the budget on {Dutch.Date(date)}",
            $"/budget?van={Uri.EscapeDataString(owner)}&datum={Input(date)}"))
        {
            Rows = totals.Count == 0 ? null : new NoticeRows(totals, Head: ["Per month", "Change"]),
        });
    }

    private LineKind ReadKind(string? text)
    {
        if (!Enum.TryParse<LineKind>(text, out var kind) || !Enum.IsDefined(kind))
            Errors["Kind"] = "Choose a kind.";
        return kind;
    }

    private string ReadOwner(LineForm form)
    {
        var owner = Clean(form.NewOwner) is null && form.Owner == BudgetView.Joint
            ? BudgetView.Joint
            : BudgetForms.Owner(form.Owner, form.NewOwner, Owners);
        if (owner.Length == 0)
            Errors["Owner"] = "Choose whose line it is.";
        Length(owner, "Owner", NameLength, Errors);
        return owner;
    }

    private IActionResult Add()
    {
        var version = ReadAmount();
        var (group, name, part) = ReadNames();
        Form.NewOwner = null;
        var owner = ReadOwner(Form);
        var kind = ReadKind(Form.Kind);
        if (Form.ThroughJoint && owner == BudgetView.Joint)
            Errors["ThroughJoint"] = "Only a personal line can be paid through the joint account. Choose a person, or remove the tick.";

        if (!Errors.ContainsKey("Group") && !Errors.ContainsKey("Name"))
        {
            var place = LineNames.Place(
                _lines, [new BudgetLine(0, owner, group, name, part, kind, [version], null)], Today(time));
            (group, name) = (place.Group, place.Name);
            if (version.From is not null && place.Taken is { } taken
                && !SentBefore(taken, new NewLine(owner, group, name, part, kind, version, Form.ThroughJoint)))
                Taken = Refuse(Errors, "Part", taken, BudgetForms.Named(taken), taken.Part is null
                    ? "Fill in for whom, or which part, this one is."
                    : "Fill in somebody or something else.");
        }

        var month = PotFields.Month(Form.Month, Errors);
        if (month is not null && !Errors.ContainsKey("Every") && (kind != LineKind.Bill || version.Rhythm.Months <= 1))
            Errors["Month"] = PotFields.MonthRefused;

        var there = Errors.ContainsKey("Amount") || Errors.ContainsKey("Every") || Errors.ContainsKey("Kind")
            ? null
            : There(new BudgetLine(0, owner, group, name, part, kind, [version with { From = null }], null), null, Form.There);

        if (Errors.Count > 0)
            return Page();

        var potSeen = balances.Revision;
        var id = store.AddLine(new NewLine(owner, group, name, part, kind, version, Form.ThroughJoint), UserId,
            Clean(Form.Note), Form.Seen);
        var missed = "";
        try
        {
            if (there is { } amount)
                missed = SaveThere(id, amount, potSeen, month);
            else if (month is not null)
                balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?> { [id] = month }),
                    potSeen);
        }
        catch (ChangedMeanwhileException)
        {
            missed = "The month is not saved: a month or a set aside amount was changed meanwhile. Choose it in the row.";
        }

        return Added(id, version, missed);
    }

    private bool SentBefore(BudgetLine taken, NewLine line) =>
        (taken.Owner, taken.Group, taken.Name, taken.Part, taken.Kind, taken.Versions[0], taken.ThroughJoint)
            == (line.Owner, line.Group, line.Name, line.Part, line.Kind, line.Amount, line.ThroughJoint)
        && _changes.Any(change => change.Kind == ChangeKind.LineAdded && change.LineId == taken.Id
            && change.UserId == UserId && change.Id > Form.Seen);

    private IActionResult Change(BudgetLine line)
    {
        if (Form.Seen != Seen(line.Id))
            return Conflict(Form);

        (Form.Kind, Form.Owner, Form.NewOwner) = (line.Kind.ToString(), line.Owner, null);
        var version = ReadAmount();
        var (group, name, part) = ReadNames();
        var from = version.From ?? default;
        var current = Errors.ContainsKey("From") ? null : line.IgnoringStop(from);
        var newAmount = current is null || (current.Amount, current.Rhythm) != (version.Amount, version.Rhythm);
        if (newAmount && !Errors.ContainsKey("From") && from >= line.StoppedFrom)
            Errors["From"] = $"The line stops on {Dutch.Date(line.StoppedFrom.Value)}. A new amount must start earlier.";

        if (Errors.Count == 0)
            (group, name) = Placed(line, group, name, part, newAmount ? version : null);

        if (Errors.Count > 0)
            return Page();

        var renamed = (group, name, part) != (line.Group, line.Name, line.Part);
        var through = line.Owner != BudgetView.Joint && Form.ThroughJoint;
        var marked = through != line.ThroughJoint;
        if (!renamed && !newAmount && !marked)
        {
            Notice = ChangeNotice.Unchanged(Clean(Form.Note) is null ? "" : "The note is not kept.");
            return Page();
        }

        long? change;
        try
        {
            change = store.ChangeLine(line.Id, group, name, part, newAmount ? version : null, Clean(Form.Note), UserId, Form.Seen,
                through);
        }
        catch (ChangedMeanwhileException)
        {
            Load(line.Id);
            return Conflict(Form);
        }

        if (newAmount)
            return Changed(line, version, change!.Value, marked ? Mark(through) : "");

        return renamed ? Renamed(line, group, name, part, marked ? Mark(through) : "") : Marked(line, through);
    }

    private (string Group, string Name) Placed(
        BudgetLine line, string group, string name, string? part, AmountVersion? amount)
    {
        var asked = line with
        {
            Group = group, Name = name, Part = part,
            Versions = amount is null ? line.Versions : [.. line.Versions, amount],
        };
        var place = LineNames.Place(Others(line), [asked], Today(time), stored: line);
        if ((group, name, part) != (line.Group, line.Name, line.Part))
            (group, name) = (place.Group, place.Name);

        if ((group, name, part) != (line.Group, line.Name, line.Part))
        {
            if (place.Taken is { } taken)
                Taken = Refuse(Errors, (group, name) == (line.Group, line.Name) ? "Part" : "Name", taken, BudgetForms.Named(taken),
                    "Choose another name, group or part.");
        }
        else if (asked.Start < line.Start
            && LineNames.Place(Others(line), [asked with { StoppedFrom = line.Start }], Today(time)).Taken is { } earlier)
            Taken = Refuse(Errors, "From", earlier, BudgetForms.Named(earlier), "Choose a later date.");

        return (group, name);
    }

    private List<BudgetLine> Others(BudgetLine line) => _lines.Where(other => other.Id != line.Id).ToList();

    private RedirectResult Added(long id, AmountVersion version, string missed)
    {
        var lines = store.Lines();
        var line = lines.Single(other => other.Id == id);
        var from = version.From!.Value;
        var notice = new ChangeNotice(
            $"Added: {Named(line.Name, line.Part)}", null, AmountText.Of(version), $"{From(from, null)}, until you stop it",
            Total(line.Owner, lines.Where(other => other.Id != id).ToList(), lines, from),
            ChangeNotice.See(line.Owner, from), OtherReading(id, version.Amount, from))
        {
            Also = missed,
        };
        if (Form.Back is null)
            return Redirected(id, notice);

        var anchor = line.On(Today(time)) is null ? GroupAnchor(line.Group) : $"regel-{id}";
        return Redirect(BudgetAddress(line.Owner, line.Group, anchor, notices.Add(notice)));
    }

    public static string GroupAnchor(string group) => $"group-{Uri.EscapeDataString(group)}";

    public static string BudgetAddress(string owner, string group, string anchor, string? message = null) =>
        $"/budget?van={Uri.EscapeDataString(owner)}&open={Uri.EscapeDataString(group)}"
        + (message is null ? "" : $"&melding={message}") + $"#{anchor}";

    private RedirectResult Changed(BudgetLine before, AmountVersion version, long change, string mark)
    {
        var lines = store.Lines();
        var after = lines.Single(line => line.Id == before.Id);
        var from = version.From!.Value;
        var old = before.IgnoringStop(from);
        return Redirected(before.Id, new ChangeNotice(
            $"Saved: {Named(after.Name, after.Part)}", old is null ? null : AmountText.Of(old), AmountText.Of(version),
            Sentences(From(from, after.NextChangeAfter(from)), mark), Total(after.Owner, Replaced(lines, before), lines, from),
            ChangeNotice.See(after.Owner, from), OtherReading(before.Id, version.Amount, from),
            before.On(from) is null ? null : IndexModel.UndoOf(after, null, [], [change])));
    }

    private RedirectResult Renamed(BudgetLine before, string group, string name, string? part, string mark)
    {
        var (old, now) = (Named(before.Name, before.Part), Named(name, part));
        var what = old == now ? $"Saved: {now} is now in the group {group}" : $"Saved: {old} is now called {now}";
        var moved = old != now && group != before.Group ? $"In the group {group} now" : "";
        return Redirected(before.Id, new ChangeNotice(what, null, null, Sentences(moved, mark), null, null, null));
    }

    private static string Sentences(params string[] texts) =>
        string.Join(". ", texts.Where(text => text.Length > 0));

    private static string Mark(bool through) =>
        through ? "Now paid through the joint account" : "No longer paid through the joint account";

    private RedirectResult Marked(BudgetLine before, bool through) => Redirected(before.Id, new ChangeNotice(
        $"Saved: {Named(before.Name, before.Part)}", null, null, Mark(through), null, null, null));

    private RedirectResult Kept(BudgetLine before, long change)
    {
        var lines = store.Lines();
        var date = new[] { Today(time), before.StoppedFrom!.Value, before.Start ?? DateOnly.MinValue }.Max();
        return Redirected(before.Id, new ChangeNotice(
            $"Kept: {Named(before.Name, before.Part)}", null, AmountText.Of(before.IgnoringStop(date)!),
            "No stop date any more", Total(before.Owner, Replaced(lines, before), lines, date),
            ChangeNotice.See(before.Owner, date), null,
            new UndoAction($"/budget/regel/{before.Id}?handler=StopAgain", [change], [])));
    }

    private RedirectResult Stopped(BudgetLine before, DateOnly stop, string what = "Stopped")
    {
        var lines = store.Lines();
        var never = stop <= before.Start;
        var last = never ? before.Start!.Value : stop.AddDays(-1);
        var changed = before.StoppedFrom is { } old && old < stop ? old : stop;
        return Redirected(before.Id, new ChangeNotice(
            $"{what}: {Named(before.Name, before.Part)}", AmountText.Of(before.IgnoringStop(last)!), null,
            never ? "It never counts" : $"Last month: {Dutch.MonthYear(last)}",
            Total(before.Owner, Replaced(lines, before), lines, changed),
            ChangeNotice.See(before.Owner, changed), null));
    }

    private static string Named(string name, string? part) => part is null ? name : $"{name}, {part}";

    private static List<BudgetLine> Replaced(IReadOnlyList<BudgetLine> lines, BudgetLine before) =>
        lines.Select(line => line.Id == before.Id ? before : line).ToList();

    private TotalText Total(string owner, IReadOnlyList<BudgetLine> before, IReadOnlyList<BudgetLine> after, DateOnly date) =>
        ChangeNotice.TotalOf(owner, before, after, date, store.Incomes(), Book);

    private NoticeLink? OtherReading(long id, decimal saved, DateOnly from) =>
        Dutch.OtherReading(Form.Amount!) is { } other && other != saved
            ? new NoticeLink($"I meant {Dutch.Euro(other)}",
                $"/budget/regel/{id}?bedrag={Uri.EscapeDataString(Input(other))}&vanaf={Input(from)}")
            : null;

    private RedirectResult Redirected(long id, ChangeNotice notice) => Redirect($"/budget/regel/{id}?melding={notices.Add(notice)}");

    private RedirectResult Redirected(long id, Notice notice) => Redirect($"/budget/regel/{id}?melding={notices.Add(notice)}");

    private IActionResult Conflict(LineForm typed)
    {
        var last = History[0];
        var lines = new List<string>
        {
            $"{last.Who} changed this line while you were busy. Nothing is saved.",
            $"{last.What}.",
            "Below is the line as it is now. Enter your change again if it is still needed.",
        };
        if (Clean(typed.Amount) is { } amount)
            lines.Add($"You entered this amount: “{amount}”.");
        if (Clean(typed.Name) is { } name)
            lines.Add($"You entered this name: “{name}”.");

        if (Clean(typed.From) is { } from)
            lines.Add($"You entered this as “Counts from”: {from}.");

        if (typed.Unit is null && Enum.TryParse<LineKind>(typed.Kind, out var kind) && Enum.IsDefined(kind))
            lines.Add($"You chose this kind: {KindLabel(kind)}.");
        if (typed.Unit is null && (Clean(typed.NewOwner) ?? Clean(typed.Owner)) is { } owner)
            lines.Add($"You chose this owner: {IndexModel.Label(owner)}.");

        Errors.Clear();
        Form = Stored();
        if (typed.Unit is not null)
            lines.AddRange(OtherTypedValues(typed, Form));
        Notice = Host.Notice.Refused(lines);
        Form.StopFrom = typed.StopFrom ?? Form.StopFrom;
        Form.Note = typed.Note;
        Form.StopNote = typed.StopNote;
        Form.CorrectNote = typed.CorrectNote;
        ModelState.Clear();
        return Page();
    }

    private static IEnumerable<string> OtherTypedValues(LineForm typed, LineForm stored)
    {
        if (Clean(typed.Group) is { } group && group != stored.Group)
            yield return $"You entered this group: “{group}”.";

        var part = Clean(typed.Part);
        if (part != stored.Part)
            yield return part is null ? "You emptied the part." : $"You entered this part: “{part}”.";

        if (stored.Owner != BudgetView.Joint && typed.ThroughJoint != stored.ThroughJoint)
            yield return typed.ThroughJoint
                ? "You ticked “Paid through the joint account”."
                : "You removed the tick “Paid through the joint account”.";

        if ((Clean(typed.Every), typed.Unit) != (stored.Every, stored.Unit))
            yield return $"You entered this as “Every”: “{Clean(typed.Every)}”, with {UnitLabel(typed.Unit)} as the period.";
    }

    private static string UnitLabel(string? unit) => unit switch
    {
        Weeks => "weeks",
        Years => "years",
        _ => "months",
    };

    private AmountVersion ReadAmount()
    {
        var amount = BudgetForms.Amount(Form.Amount, Errors);
        var rhythm = ReadRhythm(Form.Every, Form.Unit, Errors);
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
            Errors["Group"] = "Enter a group.";
        if (name is null)
            Errors["Name"] = "Enter a name.";
        Length(group, "Group", NameLength, Errors);
        Length(name, "Name", NameLength, Errors);
        Length(part, "Part", NameLength, Errors);
        return (group ?? "", name ?? "", part);
    }

    private LineForm Stored(DateOnly? at = null)
    {
        var from = FirstOfNextMonth(time);
        if (Line is null)
            return new LineForm
            {
                Every = "1", Unit = Months, Kind = nameof(LineKind.Keep), There = "", Owner = BudgetView.Joint, From = Input(from),
                Seen = _changes.Select(change => change.Id).DefaultIfEmpty().Max(),
            };

        from = at is { } asked && !(asked < Line.Start) ? asked : DefaultFrom(Line);
        var version = Line.IgnoringStop(from)!;
        var (every, unit) = BudgetForms.Every(version.Rhythm);
        return new LineForm
        {
            There = CarriedOver(Line) is { } there ? Input(there) : "",
            Carried = CarriedOver(Line) is { } carried ? Input(carried) : "",
            Amount = Input(version.Amount), Every = every, Unit = unit, Group = Line.Group, Name = Line.Name,
            Part = Line.Part, Kind = Line.Kind.ToString(), Owner = Line.Owner, ThroughJoint = Line.ThroughJoint, From = Input(from), StopFrom = Input(FirstOfNextMonth(time)), Seen = Seen(Line.Id),
            PotSeen = balances.Revision,
        };
    }

    private DateOnly DefaultFrom(BudgetLine line)
    {
        var next = ChangeFrom(time);
        return line.Start is { } start && start > next ? start : next;
    }

    private bool Load(long? id)
    {
        var changes = store.Changes();
        var lines = store.Lines();
        Owners = BudgetView.Owners(lines, store.Incomes(), users.Persons());
        _lines = lines;
        Persons = Owners.Where(person => person != BudgetView.Joint).ToList();
        Groups = lines.Select(line => line.Group).Distinct().Order(StringComparer.CurrentCulture).ToList();
        Line = lines.SingleOrDefault(line => line.Id == id);
        History = BudgetForms.History(changes.Where(change => id is not null && change.LineId == id), users, time);
        _changes = changes;
        Costs = Line is null ? null : CostsOf(Line);
        var today = Today(time);
        if (Line is { SavesUp: true } saving && PotFields.TakesSetAside(saving, today))
        {
            Held = Book.SetAsideOf(saving, today);
            Saved = Held.Known is not null || Book.UnsaidIsFull && saving.PaidFromJoint && saving.Kind == LineKind.Reserve
                ? Book.StateOf(saving, today)
                : null;
        }

        Extra = Line is null ? null : ExtraOf(Line);
        PaidThrough = Line is null ? null : PaidThroughOf(Line);
        return id is null || Line is not null;
    }

    private LineExtra? ExtraOf(BudgetLine line)
    {
        var today = Today(time);
        var lines = SavedFor.LinesOf(_lines, line.Owner, today, Book.On(_lines, today), Book.Added(_lines, today), Book.Months);
        var asked = store.ToAsk();
        var saved = asked.Contains(line.Id) ? null : lines.FirstOrDefault(other => other.Id == line.Id && other.State is not null);
        var moved = MovedOf(line.Id);
        if (saved is null && moved.Count == 0)
            return null;

        return new LineExtra(line.Id, line.Owner, saved,
            saved is null ? null : ExtraReader.FillUpOf(line.Owner, saved, lines.Where(other => !asked.Contains(other.Id)).ToList()),
            saved is null ? null : Book.NeverBelow(line, saved.There, today), extra.Revision, moved);
    }

    private List<MovedRow> MovedOf(long id)
    {
        var moves = extra.All();
        var mine = moves.Where(move => move.LineId == id || move.ToLineId == id).ToList();
        if (mine.Count == 0)
            return [];

        var who = users.All().ToDictionary(user => user.Id, user => user.Person ?? Settings.AccessModel.Name(user.Name));
        var names = transactions.Accounts().ToDictionary(account => account.Id, account => account.Name);
        string Name(string userId) => who.GetValueOrDefault(userId) is { Length: > 0 } name ? name : userId;
        string Title(long other) => _lines.Single(line => line.Id == other).Title;
        return mine
            .OrderByDescending(move => move.Id)
            .Select(move => new MovedRow(
                move.Date,
                Name(move.UserId),
                move.ToAccountId is { } account ? $"{Dutch.Euro(move.Amount)} to {names[account]}"
                    : move.LineId == id ? $"{Dutch.Euro(move.Amount)} to {Title(move.ToLineId!.Value)}"
                    : $"{Dutch.Euro(move.Amount)} from the extra of {Title(move.LineId)}",
                move.Note,
                move.UndoneOn is { } on ? $"Undone on {Dutch.Date(on)} by {Name(move.UndoneBy!)}." : null,
                moves.Where(other => other.Step == move.Step && other.UndoneOn is null).Select(other => other.Id).ToList(),
                moves.Count(other => other.Step == move.Step && other.UndoneOn is null) - 1))
            .ToList();
    }

    private LineCosts? CostsOf(BudgetLine line)
    {
        var paid = PaymentList.Of(Book.Payments, new PaymentFilter(line.Id));
        return paid.Rows.Count == 0 ? null : LineCosts.Of(paid, line, null, null, Today(time));
    }

    private PageMessage? PaidThroughOf(BudgetLine line)
    {
        var accounts = transactions.Accounts();
        var through = transactions.Purposes()
            .Where(purpose => purpose.LineIds.Contains(line.Id))
            .Select(purpose => accounts.Single(account => account.Id == purpose.AccountId))
            .Where(account => AccountPurposes.CanHaveOne(account, balances.BillsAccount))
            .Select(account => (account.Name, From: AccountPurposes.OwnFrom(Book.Payments, account.Id)))
            .ToList();
        var link = new NoticeLink("Own accounts", "/transacties/rekeningen");

        return through switch
        {
            [] => null,
            [var (name, from)] => new PageMessage($"Paid through {name}.",
                [
                    from is { } date
                        ? $"Its transfers from the joint account count here until {Dutch.Date(date.AddDays(-1))}. " +
                            $"Then from {Dutch.Date(date)} the payments of its statement count."
                        : "Its transfers from the joint account count here.",
                ],
                Link: link),
            _ => new PageMessage($"Paid through {through.Count} accounts.",
                Rows: new NoticeRows(
                    through.Select(one => new NoticeRow(one.Name, [],
                        one.From is { } date
                            ? $"transfers count until {Dutch.Date(date)}, then its own payments"
                            : "transfers count")).ToList(),
                    BudgetForms.Count(through.Count, "account")),
                Link: link),
        };
    }

    private IReadOnlyList<Change> _changes = [];

    private long Seen(long id) => _changes.Where(change => change.LineId == id).Select(change => change.Id).DefaultIfEmpty().Max();

    private string UserId => CurrentUser.From(User)!.Id;

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "This budget line does not exist.",
    };
}
