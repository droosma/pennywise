using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed record UpdateRow(long Id, string Name, AmountVersion? Now, string Value, AmountVersion Was, int Times, int Over,
    string How, string? Error, IReadOnlyList<long> Twins, string? Part, bool Reserve, BillMonth? Bill, string? Month,
    string? OpenedMonth);

public sealed record UpdateGroup(string Name, IReadOnlyList<UpdateRow> Rows);

public sealed record UpdateBudget(string Owner, IReadOnlyList<UpdateGroup> Groups, decimal PerMonth, decimal Difference, bool Changed,
    string ReserveBefore, string ReserveAfter);

[ExpiredForm]
[RequestFormLimits(ValueCountLimit = 20_000)]
public sealed class UpdateModel(BudgetStore store, ReserveReader reserves, Users users, SavedNotices notices,
    BalanceStore balances, PotUndos potUndos, TimeProvider time) : PageModel
{
    private const string Address = "/budget/bijwerken";

    private ReserveBook? _book;
    private BillMonths? _billMonths;
    private readonly Dictionary<long, int?> _months = [];
    private readonly Dictionary<long, (string Text, string? Error)> _typedMonths = [];
    private BillMonths BillMonths => _billMonths ??= new BillMonths(balances.DueMonths(), Book.Payments, Today(time));
    private ReserveBook Book => _book ??= reserves.Read();

    private IReadOnlyList<BudgetLine> _lines = [];
    private IReadOnlyList<Income> _incomes = [];
    private IReadOnlyList<string> _owners = [];

    public IReadOnlyList<UpdateBudget> Budgets { get; private set; } = [];
    public string Tab { get; private set; } = BudgetView.Joint;
    public DateOnly Shown { get; private set; }
    public string From { get; private set; } = "";
    public string? FromError { get; private set; }
    public long Seen { get; private set; }
    public List<string> Messages { get; } = [];
    public int ChangedCount { get; private set; }
    public int Unreadable { get; private set; }
    public int MonthCount => _months.Count;
    public long PotSeen { get; private set; }
    public long? Focus { get; private set; }
    public object? Notice { get; private set; }

    public void OnGet(string? van, string? fout)
    {
        Load();
        Shown = ChangeFrom(time);
        From = Input(Shown);
        Tab = van is not null && _owners.Contains(van) ? van : BudgetView.Joint;
        Notice = fout == "verlopen" ? Host.Notice.Expired : null;
        PotSeen = balances.Revision;
        Build(Shown, [], []);
    }

    public IActionResult OnPost()
    {
        Review();
        return Page();
    }

    public IActionResult OnPostSave()
    {
        var (changes, from, blocked) = Review();
        if (blocked)
            return Page();
        if (changes.Count == 0 && _months.Count == 0)
            return Back(Tab, ChangeNotice.Unchanged());

        IReadOnlyList<long> made = [];
        PotChange? saved = null;
        var missed = false;
        try
        {
            if (changes.Count > 0)
                made = store.ChangeEach(changes, UserId, long.Parse(Request.Form["Seen"].ToString(), CultureInfo.InvariantCulture));
        }
        catch (ChangedMeanwhileException)
        {
            return Again();
        }

        try
        {
            if (_months.Count > 0)
                saved = balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart>(), _months), PotSeen);
        }
        catch (ChangedMeanwhileException)
        {
            if (changes.Count == 0)
                return Again();
            missed = true;
        }

        var readings = changes
            .Select(change => (change, Typed: Request.Form[$"a{change.LineId}"].ToString()))
            .Where(pair => Dutch.OtherReading(pair.Typed) is { } other && other != pair.change.Version.Amount)
            .Select(pair => (Line: Named(Line(pair.change.LineId)), Typed: pair.Typed.Trim(), Saved: pair.change.Version.Amount));
        var pot = saved is null ? null : potUndos.Add(saved);
        if (changes.Count == 0)
            return Back(Tab, new ChangeNotice($"Saved: {BudgetForms.Count(saved!.DueMonths.Count, "month")}", null, null,
                saved.DueMonths.Count == 1 ? $"{Named(Line(saved.DueMonths.Keys.Single()))}: {PotFields.Said(saved, Line)}" : "",
                null, null, null, new UndoAction($"{Address}?handler=Undo&van={Uri.EscapeDataString(Tab)}&pot={pot}", [], [])));

        var also = missed ? "The amounts are saved. The months are not: a month or a set aside amount was changed meanwhile."
            : saved is null ? "" : $"{BudgetForms.Count(saved.DueMonths.Count, "month")} saved too.";
        return Back(Tab, Message("Saved", changes.Select(change => change.LineId).ToList(), from, _lines, made, readings, pot, also));
    }

    private PageResult Again()
    {
        Messages.Clear();
        Review();
        return Page();
    }

    public IActionResult OnPostUndo(string? van, string? pot)
    {
        Load();
        var owner = van is not null && _owners.Contains(van) ? van : BudgetView.Joint;
        var potChange = potUndos.Find(pot);
        if (pot is not null && (potChange is null || !balances.Stands(potChange)))
            return NothingUndone(owner);

        var ids = Request.Form["change"].Select(text => long.TryParse(text, out var id) ? id : 0).ToList();
        var made = store.Changes().Where(change => ids.Contains(change.Id)).ToList();
        if (potChange is not null && ids.Count == 0)
        {
            if (!PotFields.TryRevert(balances, potChange))
                return NothingUndone(owner);
            potUndos.Remove(pot!);
            return Back(owner, new ChangeNotice(
                $"Undone: {BudgetForms.Count(potChange.DueMonths.Count, "month")}", null, null, "", null, null, null));
        }

        if (made.Count == 0 || made.Count != ids.Count
            || made.Any(change => change is not { Kind: ChangeKind.AmountChanged, LineId: not null, Old: not null }))
            return BadRequest();

        IReadOnlyList<long> undone;
        try
        {
            undone = store.Undo(ids, UserId);
        }
        catch (ChangedMeanwhileException exception)
        {
            Load();
            var changed = exception.LineId!.Value;
            var last = History(changed)[0];
            return Back(owner, Host.Notice.Refused(
                [$"{last.Who} changed {Named(Line(changed))} after this save. Nothing is undone.", $"{last.What}."]));
        }

        var also = "";
        if (potChange is not null)
        {
            if (PotFields.TryRevert(balances, potChange))
            {
                potUndos.Remove(pot!);
                also = "The next Undo brings back only the amounts, not the months.";
            }
            else
                also = "The amounts are undone. The months are not: a month or a set aside amount was changed meanwhile.";
        }

        var lines = made.Select(change => change.LineId!.Value).ToList();
        Tab = owner;
        return Back(owner, Message("Undone", lines, made[0].New!.From!.Value, _lines, undone, [], also: also));
    }

    private RedirectResult NothingUndone(string owner) =>
        Back(owner, Host.Notice.Refused(["This was changed after that save, or the page is too old. Nothing is undone."]));

    private (IReadOnlyList<NewAmount> Changes, DateOnly From, bool Blocked) Review()
    {
        Load();
        var form = Request.Form;
        var tab = form["Tab"].ToString();
        Tab = _owners.Contains(tab) ? tab : BudgetView.Joint;
        Shown = DateOnly.TryParseExact(form["Shown"], DateFormat, out var shown) ? shown : ChangeFrom(time);
        From = form["From"].ToString();
        var errors = new Dictionary<string, string>();
        var from = BudgetForms.Date(From, "From", errors);
        FromError = errors.GetValueOrDefault("From");
        if (FromError is not null)
            from = Shown;
        var seen = long.TryParse(form["Seen"], out var last) ? last : 0;
        var changedSince = store.Changes().Where(change => change.Id > seen).Select(change => change.LineId).ToHashSet();

        var kept = new Dictionary<long, (string Text, AmountVersion Was, string? Error)>();
        var changes = new List<NewAmount>();
        foreach (var key in form.Keys.Where(key => key.Length > 1 && key[0] == 'a'))
        {
            if (!long.TryParse(key[1..], out var id) || _lines.SingleOrDefault(line => line.Id == id) is not { } line
                || Was(form[$"w{id}"]) is not { } was)
                continue;

            var text = form[key].ToString();
            var readable = Dutch.TryAmount(text, out var amount) && amount >= 0;
            if (readable && amount == was.Amount)
                continue;

            if (changedSince.Contains(id))
            {
                var history = History(id)[0];
                Messages.Add($"{history.Who} changed {Named(line)} while you were busy. Nothing is saved.");
                Messages.Add($"{history.What}. You entered “{text.Trim()}”.");
                continue;
            }

            var current = line.On(from);
            if (current is null)
            {
                kept[id] = (text, was, $"{Named(line)} does not count on {Dutch.Date(from)}. Choose another date, " +
                    $"or set the amount back to {Input(was.Amount)}.");
                continue;
            }

            var moved = (current.Amount, current.Rhythm) != (was.Amount, was.Rhythm);
            if (readable && moved && amount == current.Amount && current.Rhythm == was.Rhythm)
                continue;

            string? error = null;
            if (!readable)
            {
                var wrong = new Dictionary<string, string>();
                Amount(text, wrong);
                error = wrong["Amount"];
                Unreadable++;
            }
            else
            {
                changes.Add(new NewAmount(id, new AmountVersion(amount, current.Rhythm, from)));
                if (moved)
                    error = $"On {Dutch.Date(from)} this is {Dutch.Euro(current.Amount)} {Dutch.Rhythm(current.Rhythm)}, " +
                        $"not {Dutch.Euro(was.Amount)} {Dutch.Rhythm(was.Rhythm)}. Check what you typed.";
            }

            kept[id] = (text, current, error);
        }

        ReadMonths(form);
        var blocked = FromError is not null || Messages.Count > 0 || kept.Values.Any(value => value.Error is not null)
            || _typedMonths.Values.Any(value => value.Error is not null);
        Build(from, kept, changes);
        if (FromError is null)
        {
            Shown = from;
            From = Input(from);
        }

        return (changes, from, blocked);
    }

    private void ReadMonths(IFormCollection form)
    {
        var today = Today(time);
        PotSeen = long.TryParse(form["PotSeen"], out var seen) ? seen : 0;
        foreach (var line in _lines.Where(line => Float.NeedsDueMonth(line, today)))
        {
            if (!form.ContainsKey($"m{line.Id}"))
                continue;

            var text = form[$"m{line.Id}"].ToString();
            if (!PotFields.MonthChanged(text, form[$"o{line.Id}"]))
                continue;

            var errors = new Dictionary<string, string>();
            var month = PotFields.Month(text, errors);
            _typedMonths[line.Id] = (text, errors.GetValueOrDefault("Month"));
            if (errors.Count == 0)
                _months[line.Id] = month;
        }

        if (_months.Count > 0 && PotSeen != balances.Revision)
        {
            Messages.Add("A month or a set aside amount was changed while you were busy. Nothing is saved.");
            Messages.Add("Check what is shown and save again.");
            PotSeen = balances.Revision;
        }
    }

    private void Build(DateOnly date, Dictionary<long, (string Text, AmountVersion Was, string? Error)> kept,
        IReadOnlyList<NewAmount> changes)
    {
        var today = Today(time);
        var persons = users.Persons();
        var together = store.ChangedTogether();
        var after = AmountUpdate.Apply(_lines, changes);
        var addedBefore = Book.Added(_lines, date);
        var addedAfter = Book.Added(after, date);
        var holding = Book.Holding(_lines, date);

        UpdateRow Row(BudgetLine line)
        {
            var current = line.On(date);
            var entry = kept.TryGetValue(line.Id, out var found) ? found : default;
            var was = current ?? entry.Was;
            var reserve = line.Kind == LineKind.Reserve;
            var (times, over) = current is null || reserve ? (0, 1) : AmountUpdate.PerYearFraction(line.Kind, current.Rhythm);
            var twins = LineOffers.For(_lines, line.Id, date, persons, together)
                .Where(offer => offer.OtherPart && offer.Ticked)
                .Select(offer => offer.Line.Id)
                .ToList();
            var how = Dutch.Rhythm(was.Rhythm) + (line.Kind == LineKind.Refund ? " · refund" : "") + (reserve ? " · stop saving" : line.Kind == LineKind.Keep ? " · keep saving" : "");
            if (addedBefore.TryGetValue(line.Id, out var counted) && counted == 0m && current is not null)
                how += holding.Contains(line.Id) ? " · full, does not count" : " · does not count this month";
            var bill = current is null ? null : BillMonths.Of(line);
            var opened = bill?.Typed?.ToString(CultureInfo.InvariantCulture) ?? "";
            var typed = _typedMonths.TryGetValue(line.Id, out var month);
            return new UpdateRow(line.Id, Named(line), line.On(today), entry.Text ?? Input(was.Amount), was, times, over, how,
                entry.Error ?? month.Error, twins, line.Part, reserve, bill, typed ? month.Text : opened, opened);
        }

        UpdateBudget Budget(string owner)
        {
            var view = BudgetView.Of(_lines, _incomes, owner, date, addedBefore).All;
            var ordered = view.Rows.OrderByDescending(group => group.Total.PerYear)
                .SelectMany(group => group.Rows.SelectMany(row => row.LineId is null ? row.Rows : [row]))
                .Select(row => Line(row.LineId!.Value))
                .ToList();
            var missing = _lines.Where(line => line.Owner == owner && line.On(date) is null && kept.ContainsKey(line.Id));
            var groups = ordered.Concat(missing)
                .GroupBy(line => line.Group)
                .Select(group => new UpdateGroup(group.Key, group.Select(Row).ToList()))
                .ToList();
            var later = BudgetView.Of(after, _incomes, owner, date, addedAfter).All;
            var total = later.Total.PerMonth;
            var changed = groups.SelectMany(group => group.Rows).Any(row => kept.ContainsKey(row.Id));
            return new UpdateBudget(owner, groups, total, total - view.Total.PerMonth, changed,
                ReservePerYear(view), ReservePerYear(later));
        }

        Budgets = _owners.Select(Budget).ToList();
        ChangedCount = kept.Count;
        Seen = store.Changes().Select(change => change.Id).DefaultIfEmpty().Max();

        var wrong = Budgets
            .SelectMany(budget => budget.Groups.SelectMany(group => group.Rows).Select(row => (budget.Owner, Row: row)))
            .FirstOrDefault(pair => pair.Row.Error is not null);
        if (wrong.Row is not null && FromError is null)
            (Tab, Focus) = (wrong.Owner, wrong.Row.Id);
    }

    private string ReservePerYear(BudgetRow all)
    {
        var ids = _lines.Where(line => line.Kind == LineKind.Reserve).Select(line => line.Id).ToHashSet();
        var sum = Leaves(all).Where(row => ids.Contains(row.LineId!.Value)).Sum(row => row.Total.PerYear);
        return decimal.Round(sum * 100m * 1_000_000_000_000m).ToString("F0", CultureInfo.InvariantCulture);
    }

    private static IEnumerable<BudgetRow> Leaves(BudgetRow row) =>
        row.LineId is null ? row.Rows.SelectMany(Leaves) : [row];

    private static AmountVersion? Was(string? text)
    {
        var parts = text?.Split(';') ?? [];
        if (parts.Length != 3 || !long.TryParse(parts[0], out var cents) || !int.TryParse(parts[1], out var months)
            || !int.TryParse(parts[2], out var weeks) || (months <= 0 && weeks <= 0))
            return null;

        return new AmountVersion(cents / 100m, months > 0 ? Rhythm.EveryMonths(months) : Rhythm.EveryWeeks(weeks), null);
    }

    public static string Was(AmountVersion version) => string.Create(CultureInfo.InvariantCulture,
        $"{Cents(version.Amount)};{version.Rhythm.Months};{version.Rhythm.Weeks}");

    public static long Cents(decimal amount) => (long)(amount * 100);

    private ChangeNotice Message(string verb, IReadOnlyList<long> ids, DateOnly from, IReadOnlyList<BudgetLine> before,
        IReadOnlyList<long> changes, IEnumerable<(string Line, string Typed, decimal Saved)> more, string? pot = null,
        string also = "")
    {
        var after = store.Lines();
        var owners = ids.Select(id => Line(id).Owner).Distinct().ToList();
        var main = owners.Contains(Tab) ? Tab : owners[0];

        TotalText Total(string owner)
        {
            var total = BudgetView.Of(after, _incomes, owner, from, Book.Added(after, from)).All.Total.PerMonth;
            return new TotalText(IndexModel.Label(owner), total,
                total - BudgetView.Of(before, _incomes, owner, from, Book.Added(before, from)).All.Total.PerMonth);
        }

        var said = new List<string>();
        var rows = new List<NoticeRows>();
        var others = owners.Where(owner => owner != main).Select(Total)
            .Select(other => new NoticeRow(other.Budget, [Dutch.Euro(other.PerMonth), Dutch.MoreOrLess(other.Difference)]))
            .ToList();
        if (others.Count > 0)
            rows.Add(new NoticeRows(others, Head: ["Per month", "Change"]));
        var planned = after.Where(line => ids.Contains(line.Id))
            .Select(line => (Line: line, Date: line.NextChangeAfter(from)))
            .Where(pair => pair.Date is not null)
            .ToList();
        if (planned.Count > 0)
        {
            var first = planned.Min(pair => pair.Date)!.Value;
            var names = planned.Where(pair => pair.Date == first).Select(pair => Named(pair.Line)).ToList();
            said.Add($"A planned change takes over on {Dutch.Date(first)} for " +
                (names.Count == 1 ? names[0] : $"{names.Count} lines") + ".");
            if (names.Count > 1)
                rows.Add(new NoticeRows(names.Select(name => new NoticeRow(name, [])).ToList(), $"Which {names.Count} lines"));
        }

        var readings = more.ToList();
        if (readings.Count == 1)
            said.Add($"You typed {readings[0].Typed} for {readings[0].Line}: saved as {Dutch.Euro(readings[0].Saved)}.");
        else if (readings.Count > 1)
            rows.Add(new NoticeRows(
                readings.Select(reading => new NoticeRow(reading.Line, [reading.Typed, Dutch.Euro(reading.Saved)])).ToList(),
                $"Check {readings.Count} amounts that you typed", ["Typed", "Saved as"]));
        return new ChangeNotice($"{verb}: {BudgetForms.Count(ids.Count, "amount")} from {Dutch.Date(from)}", null, null,
            string.Join(" ", said), Total(main), ChangeNotice.See(main, from), null,
            new UndoAction($"{Address}?handler=Undo&van={Uri.EscapeDataString(main)}" + (pot is null ? "" : $"&pot={pot}"),
                changes, []))
        {
            Also = also,
            Rows = rows,
        };
    }

    private RedirectResult Back(string owner, ChangeNotice notice) => Back(owner, notices.Add(notice));

    private RedirectResult Back(string owner, Notice notice) => Back(owner, notices.Add(notice));

    private RedirectResult Back(string owner, string key) =>
        Redirect($"/budget?van={Uri.EscapeDataString(owner)}&melding={key}");

    private void Load()
    {
        _lines = store.Lines();
        _incomes = store.Incomes();
        _owners = BudgetView.Owners(_lines, _incomes, users.Persons());
    }

    private BudgetLine Line(long id) => _lines.Single(line => line.Id == id);

    private IReadOnlyList<HistoryEntry> History(long id) =>
        BudgetForms.History(store.Changes().Where(change => change.LineId == id), users, time);

    private string UserId => CurrentUser.From(User)!.Id;
}
