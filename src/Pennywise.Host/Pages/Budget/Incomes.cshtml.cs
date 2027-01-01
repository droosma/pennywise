using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Budget;

public sealed class IncomeForm
{
    public string? Amount { get; set; }
    public string? Owner { get; set; }
    public string? NewOwner { get; set; }
    public string? From { get; set; }
    public string? Note { get; set; }
    public long Seen { get; set; }
}

[ExpiredForm]
public sealed class IncomesModel(BudgetStore store, Users users, SavedNotices notices, TimeProvider time) : PageModel
{
    public IncomeForm Form { get; private set; } = new();
    public Dictionary<string, string> Errors { get; } = [];
    public object? Notice { get; private set; }
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public IReadOnlyList<HistoryEntry> History { get; private set; } = [];
    public IReadOnlyList<Income> Current { get; private set; } = [];
    public DateOnly CurrentOn => FirstOfNextMonth(time);

    public void OnGet(string? melding, string? fout, string? bedrag, string? vanaf, string? van)
    {
        var seen = Load();
        Notice = fout == "verlopen" ? Host.Notice.Expired : (object?)notices.FindChange(melding) ?? notices.Find(melding);
        Form = new IncomeForm { From = Clean(vanaf) ?? Input(FirstOfNextMonth(time)), Owner = van, Seen = seen };
        if (Dutch.TryAmount(bedrag ?? "", out var amount))
            Form.Amount = Input(amount);
    }

    public IActionResult OnPost(IncomeForm form)
    {
        var seen = Load();
        Form = form;
        if (form.Seen != seen)
            return Conflict(seen);

        var amount = BudgetForms.Amount(form.Amount, Errors);
        var owner = BudgetForms.Owner(form.Owner, form.NewOwner, Owners);
        if (owner.Length == 0 || owner == BudgetView.Joint)
            Errors["Owner"] = "Choose whose income it is.";
        Length(owner, "Owner", NameLength, Errors);
        var from = Date(form.From, "From", Errors);
        Length(form.Note, "Note", NoteLength, Errors);
        if (Errors.Count > 0)
            return Page();

        var before = store.Incomes();
        try
        {
            store.AddIncome(new Income(owner, amount, from), CurrentUser.From(User)!.Id, Clean(form.Note), form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            return Conflict(Load());
        }

        return Redirect($"/budget/inkomen?melding={notices.Add(Saved(before, owner, amount, from))}");
    }

    private ChangeNotice Saved(IReadOnlyList<Income> before, string owner, decimal amount, DateOnly from)
    {
        var after = store.Incomes();
        var later = after.Where(income => income.Owner == owner && income.From > from).Min(income => income.From);
        var current = Shares.Current(before, from);
        var old = current.SingleOrDefault(income => income.Owner == owner);
        var total = Shares.Current(after, from).Sum(income => income.Amount);
        var other = Dutch.OtherReading(Form.Amount!);

        return new ChangeNotice(
            $"{(old is null ? "Added" : "Saved")}: Income of {owner}",
            old is null ? null : new AmountText(old.Amount, "per month"),
            new AmountText(amount, "per month"),
            From(from, later),
            new TotalText("Total income", total, total - current.Sum(income => income.Amount)),
            new NoticeLink($"See {Dutch.MonthYear(from)}", $"/budget?datum={Input(from)}"),
            other is { } meant && meant != amount
                ? new NoticeLink($"I meant {Dutch.Euro(meant)}",
                    $"/budget/inkomen?van={Uri.EscapeDataString(owner)}&bedrag={Uri.EscapeDataString(Input(meant))}&vanaf={Input(from)}")
                : null);
    }

    private PageResult Conflict(long seen)
    {
        var last = History[0];
        Notice = Host.Notice.Refused(
        [
            $"{last.Who} changed an income while you were busy. Nothing is saved.",
            $"{last.What}.",
            "Check what you entered and save again if it is still right.",
        ]);
        ModelState.Clear();
        Form.Seen = seen;
        return Page();
    }

    private long Load()
    {
        var changes = store.Changes().Where(change => change.Kind == ChangeKind.IncomeAdded).ToList();
        Owners = BudgetView.Owners(store.Lines(), store.Incomes(), users.Persons()).Where(owner => owner != BudgetView.Joint).ToList();
        History = BudgetForms.History(changes, users, time);
        Current = Shares.Current(store.Incomes(), CurrentOn);
        return changes.Select(change => change.Id).DefaultIfEmpty().Max();
    }
}
