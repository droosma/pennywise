using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed class UseForm
{
    public long Line { get; set; }
    public string? Amount { get; set; }
    public string? To { get; set; }
    public string? There { get; set; }
}

public sealed record UseChoice(string Value, string Label);

public sealed record UseLine(long Id, string Name, decimal There, decimal Extra, decimal? NeverBelow, string Amount,
    string? To, IReadOnlyList<UseChoice> Accounts, IReadOnlyList<UseChoice> Lines, string? From, string? Error);

[ExpiredForm]
public sealed class ExtraModel(
    BudgetStore store, Users users, ReserveReader reserves, ExtraStore extra, ExtraReader expected,
    TransactionStore transactions, BalanceStore balances, SavedNotices notices, TimeProvider time) : PageModel
{
    private const int NoteLength = 200;

    private IReadOnlyList<BudgetLine> _lines = [];
    private IReadOnlyList<SavedLine> _saved = [];
    private IReadOnlyList<Account> _accounts = [];
    private ReserveBook _book = null!;
    private DateOnly _today;

    public string Owner { get; private set; } = BudgetView.Joint;
    public IReadOnlyList<UseLine> Rows { get; private set; } = [];
    public IReadOnlyList<UseChoice> MoneyIn { get; private set; } = [];
    public string? ChosenMoneyIn { get; private set; }
    public string? NoAccount { get; private set; }
    public long Seen { get; private set; }
    public long? Only { get; private set; }
    public string? Note { get; private set; }
    public Notice? Notice { get; private set; }

    private string UserId => CurrentUser.From(User)!.Id;

    public IActionResult OnGet(string? van, long? regel, string? to, string? melding, string? fout)
    {
        Load(van);
        Only = regel;
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        Rows = Listed([], new Dictionary<long, string>(), to);
        return Page();
    }

    public IActionResult OnPost(string? van, long? regel, List<UseForm> rows, long? moneyIn, string? note, long seen)
    {
        Load(van);
        Only = regel;
        ChosenMoneyIn = moneyIn?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Owner != van || rows.Select(row => row.Line).Distinct().Count() != rows.Count)
            return BadRequest();

        if (moneyIn is { } chosen && !_accounts.Any(account => account.Id == chosen && account.Owner == Owner))
            return BadRequest();

        var errors = new Dictionary<long, string>();
        var moves = new List<(NewExtraMove Move, SavedLine Line)>();
        foreach (var row in rows)
        {
            if (Clean(row.Amount) is null)
                continue;

            if (!Dutch.TryAmount(row.Amount!, out var amount))
            {
                errors[row.Line] = "This is not an amount. Type for example 150,00.";
                continue;
            }

            if (amount == 0m)
                continue;

            if (_saved.SingleOrDefault(line => line.Id == row.Line) is not { State: not null } line)
                return Refused("A line of this list was changed. Nothing is saved.", rows, note);

            if (amount < 0)
                errors[line.Id] = "An amount cannot be below zero.";
            else if (row.There != Input(line.There))
                errors[line.Id] = $"This line changed after you opened the page: there is now {Dutch.There(line.There)}, " +
                    $"of which {Dutch.Euro(line.Extra)} extra. Look at the amount and save again.";
            else if (amount > line.There)
                errors[line.Id] = $"There is only {Dutch.There(Math.Max(0m, line.There))} on this line.";
            else if (Target(line, row.To, moneyIn) is not { } move)
                errors[line.Id] = "Choose where it goes from the list.";
            else
                moves.Add((move with { Amount = amount }, line));
        }

        if (errors.Count > 0)
            return Refused("Nothing is saved. Look at the lines with a message.", rows, note, errors);
        if (moves.Count == 0)
            return Refused("Nothing is moved: every amount is empty.", rows, note);
        var why = Clean(note) ?? "";
        if (why.Length > NoteLength)
            return Refused($"Nothing is saved. Keep the reason under {NoteLength} characters.", rows, note);

        long step;
        try
        {
            step = extra.Add(moves.Select(move => move.Move).ToList(), _today, UserId, why, seen);
        }
        catch (ChangedMeanwhileException)
        {
            return Refused("Money was moved on another screen meanwhile. Nothing is saved.", rows, note);
        }

        if (moneyIn is { } account && moves.Any(move => !move.Line.ThroughJoint && move.Move.ToAccountId is not null))
            balances.SetSavedIn(Owner, account);

        return Done(step, moves);
    }

    public IActionResult OnPostFillUp(string? van, long from, long to, string? amount, long seen)
    {
        Load(van);
        var line = _saved.SingleOrDefault(line => line.Id == to);
        if (line is null || ExtraReader.FillUpOf(Owner, line, _saved) is not { } fill || fill.From != from
            || Input(fill.Amount) != amount)
            return Refusal("These lines changed after you opened the page. Nothing is moved.");

        var donor = _saved.Single(other => other.Id == from);
        var move = new NewExtraMove(from, to, null, null, fill.Amount);
        long step;
        try
        {
            step = extra.Add([move], _today, UserId, "", seen);
        }
        catch (ChangedMeanwhileException)
        {
            return Refusal("Money was moved on another screen meanwhile. Nothing is moved.");
        }

        return Done(step, [(move, donor)]);
    }

    public IActionResult OnPostUndo(string? van, long[] move, long? regel)
    {
        Load(van);
        var chosen = extra.All().Where(made => move.Contains(made.Id) && made.UndoneOn is null).ToList();
        var transfers = expected.Transfers()
            .Where(transfer => transfer.Transfer.MoveIds.Any(id => chosen.Any(made => made.Id == id)))
            .ToList();
        var said = chosen.Count == 0 || !extra.Undo(chosen.Select(made => made.Id).ToList(), _today, UserId)
            ? new Notice(["This is already undone. Nothing is changed."])
            : new Notice(UndoneWords(chosen, transfers));
        var message = notices.Add(said);
        return Redirect(regel is { } line
            ? $"/budget/regel/{line}?melding={message}"
            : $"/budget?van={Uri.EscapeDataString(Owner)}&melding={message}");
    }

    private IReadOnlyList<string> UndoneWords(IReadOnlyList<ExtraMove> undone, IReadOnlyList<ExpectedTransfer> transfers)
    {
        var said = transfers
            .Select(transfer => transfer.Transfer.SeenOn is not null || transfer.Transfer.Done
                ? $"Undone. The money is in {transfer.To}: move {Dutch.Euro(transfer.Transfer.Amount)} back to " +
                  $"{transfer.From} if you want it there again."
                : $"Undone: {Dutch.Euro(transfer.Transfer.Amount)} is back on the lines. Do not move it to {transfer.To}.")
            .ToList();
        var between = undone.Where(made => made.ToLineId is not null).ToList();
        if (between.Count > 0)
            said.Add($"Undone: {Dutch.Euro(between.Sum(made => made.Amount))} is back on " +
                $"{And(between.Select(made => Title(made.LineId)).Distinct().ToList())}.");

        return said;
    }

    private RedirectToPageResult Done(long step, IReadOnlyList<(NewExtraMove Move, SavedLine Line)> moves)
    {
        var lines = moves
            .Where(move => move.Move.ToAccountId is not null)
            .GroupBy(move => (From: move.Move.FromAccountId!.Value, To: move.Move.ToAccountId!.Value))
            .Select(same => $"Move {Dutch.Euro(same.Sum(move => move.Move.Amount))} from {AccountName(same.Key.From)} " +
                $"to {AccountName(same.Key.To)}.")
            .ToList();
        var between = moves.Where(move => move.Move.ToLineId is not null).ToList();
        if (between is [var one])
            lines.Add($"{Dutch.Euro(one.Move.Amount)} of {one.Line.Name} is now on {Title(one.Move.ToLineId!.Value)}.");
        else if (between.Count > 1)
            lines.Add($"{Dutch.Euro(between.Sum(move => move.Move.Amount))} moved between {between.Count} pairs of lines.");

        var left = moves.Where(move => move.Move.Amount > move.Line.Extra)
            .Select(move => new NoticeRow($"{move.Line.Name} has left", [Dutch.Euro(move.Line.There - move.Move.Amount)]))
            .ToList();
        var ids = extra.All().Where(made => made.Step == step).Select(made => made.Id).ToList();
        var fields = ids.Select((id, index) => (Key: $"move[{index}]", Value: $"{id}"))
            .Append((Key: "van", Value: Owner))
            .ToDictionary(field => field.Key, field => field.Value);
        var notice = new Notice(lines)
        {
            Rows = left.Count == 0 ? null : new NoticeRows(left),
            Undo = new PostedUndo("/budget/extra?handler=Undo", fields),
        };
        return RedirectToPage("/Budget/Index", new { van = Owner, melding = notices.Add(notice) });
    }

    private NewExtraMove? Target(SavedLine line, string? to, long? moneyIn)
    {
        var parts = (to ?? "").Split(':');
        if (parts.Length != 2 || !long.TryParse(parts[1], out var id))
            return null;

        if (parts[0] == "line")
            return Targets(line).Any(other => other.Id == id) ? new NewExtraMove(line.Id, id, null, null, 0m) : null;

        var from = SourceOf(line) ?? (line.ThroughJoint || Owner == BudgetView.Joint ? null : moneyIn);
        return parts[0] == "account" && from is { } source && Destinations(source).Any(account => account.Id == id)
            ? new NewExtraMove(line.Id, null, source, id, 0m)
            : null;
    }

    private long? SourceOf(SavedLine line)
    {
        if (Owner == BudgetView.Joint || line.ThroughJoint)
        {
            var joint = _accounts.Where(account => account.Kind == AccountKind.Joint).ToList();
            return balances.BillsAccount ?? (joint.Count == 1 ? joint[0].Id : null);
        }

        var own = _accounts.Where(account => account.Owner == Owner && account.Kind != AccountKind.CreditCard).ToList();
        return balances.SavedIn(Owner) ?? (own.Count == 1 ? own[0].Id : null);
    }

    private IEnumerable<Account> Destinations(long? from) => _accounts
        .Where(account => account.Id != from && account.Kind is not (AccountKind.CreditCard or AccountKind.Joint))
        .OrderBy(account => account.Owner == Owner ? 0 : account.Owner == BudgetView.Joint ? 1 : 2)
        .ThenBy(account => account.Kind == AccountKind.Pot ? 0 : account.Kind == AccountKind.Bills ? 2 : 1)
        .ThenBy(account => transactions.Purposes().Any(purpose => purpose.AccountId == account.Id && purpose.LineIds.Count > 0))
        .ThenBy(account => account.Name, StringComparer.Ordinal);

    private IEnumerable<SavedLine> Targets(SavedLine line) => _saved
        .Where(other => other.Id != line.Id && other.State is not null && other.ThroughJoint == line.ThroughJoint);

    private IReadOnlyList<UseLine> Listed(
        IReadOnlyList<UseForm> typed, IReadOnlyDictionary<long, string> errors, string? to)
    {
        var listed = _saved
            .Where(line => line.State is not null && (Only is { } only
                ? line.Id == only && line.There > 0
                : line.Extra > 0 || typed.Any(row => row.Line == line.Id)))
            .ToList();
        var personal = listed.Where(line => Owner != BudgetView.Joint && !line.ThroughJoint && SourceOf(line) is null)
            .ToList();
        MoneyIn = personal.Count == 0
            ? []
            : _accounts.Where(account => account.Owner == Owner && account.Kind != AccountKind.CreditCard)
                .Select(account => new UseChoice($"{account.Id}", account.Name))
                .ToList();

        return listed.Select(line =>
        {
            var from = SourceOf(line);
            var unsaid = from is null && MoneyIn.Count > 0 && personal.Contains(line);
            var accounts = from is null && !unsaid
                ? []
                : Destinations(from).Select(account => new UseChoice($"account:{account.Id}", account.Name)).ToList();
            var lines = Targets(line)
                .OrderBy(other => other.There)
                .Select(other => new UseChoice($"line:{other.Id}", $"{other.Name}, {Dutch.There(other.There)} there"))
                .ToList();
            var sent = typed.FirstOrDefault(row => row.Line == line.Id);
            var first = to == "line" || accounts.Count == 0 ? lines.FirstOrDefault() : accounts[0];
            if (from is null && !unsaid)
                NoAccount = "To move money to savings, first import a statement of the account where it is now.";

            return new UseLine(line.Id, line.Name, line.There, line.Extra,
                _book.NeverBelow(_lines.Single(other => other.Id == line.Id), line.There, _today),
                sent is null ? Input(line.Extra) : sent.Amount ?? "", sent?.To ?? first?.Value, accounts, lines,
                from is { } source ? AccountName(source) : null, errors.GetValueOrDefault(line.Id));
        }).ToList();
    }

    private PageResult Refused(string message, IReadOnlyList<UseForm> typed, string? note,
        IReadOnlyDictionary<long, string>? errors = null)
    {
        Notice = Notice.Refused([message]);
        Note = note;
        Seen = extra.Revision;
        Rows = Listed(typed, errors ?? new Dictionary<long, string>(), null);
        return Page();
    }

    private PageResult Refusal(string message) => Refused(message, [], null);

    private void Load(string? van)
    {
        _today = Today(time);
        _lines = store.Lines();
        _accounts = transactions.Accounts();
        _book = reserves.Read();
        var owners = users.Persons().Prepend(BudgetView.Joint).ToList();
        Owner = van is not null && owners.Contains(van) ? van : BudgetView.Joint;
        var asked = store.ToAsk();
        _saved = SavedFor.LinesOf(_lines, Owner, _today, _book.On(_lines, _today), _book.Added(_lines, _today), _book.Months)
            .Where(line => !asked.Contains(line.Id))
            .ToList();
        Seen = extra.Revision;
    }

    private string Title(long id) => _lines.Single(line => line.Id == id).Title;

    private string AccountName(long id) => _accounts.Single(account => account.Id == id).Name;

    private static string And(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
}
