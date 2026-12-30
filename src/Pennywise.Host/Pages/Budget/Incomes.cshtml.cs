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
    public Notice? Notice { get; private set; }
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public IReadOnlyList<HistoryEntry> History { get; private set; } = [];

    public void OnGet(string? melding, string? fout)
    {
        var seen = Load();
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        Form = new IncomeForm { From = Input(FirstOfNextMonth(time)), Seen = seen };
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

    private Notice Saved(IReadOnlyList<Income> before, string owner, decimal amount, DateOnly from)
    {
        var after = store.Incomes();
        var next = after.Where(income => income.Owner == owner && income.From > from).Min(income => income.From);
        var perMonth = Shares.Current(after, from).Where(income => income.Owner == owner).Sum(income => income.Amount)
            - Shares.Current(before, from).Where(income => income.Owner == owner).Sum(income => income.Amount);
        var total = Shares.Current(after, from).Sum(income => income.Amount);

        var lines = new List<string>
        {
            "Saved.",
            $"You typed “{Form.Amount!.Trim()}”. Read as {Dutch.Euro(amount)} per month.",
            $"This changes the period {Period(from, next)}.",
        };
        if (next is { } date)
        {
            var later = Shares.Current(after, date).Single(income => income.Owner == owner);
            lines.Add($"From {Dutch.Date(date)} it is {Dutch.Euro(later.Amount)} per month.");
        }
        lines.Add($"Difference for {owner}: {Dutch.Change(perMonth)} per month, {Dutch.Change(perMonth * 12)} per year.");
        lines.Add($"Difference for the total income: {Dutch.Change(perMonth)} per month, {Dutch.Change(perMonth * 12)} per year.");
        lines.Add($"The total income is then {Dutch.Euro(total)} per month, {Dutch.Euro(total * 12)} per year.");

        return new Notice(lines, new NoticeLink($"See the split on {Dutch.Date(from)}", $"/budget?datum={Input(from)}"));
    }

    private PageResult Conflict(long seen)
    {
        var last = History[0];
        Notice = new Notice(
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
        Owners = BudgetView.Owners(store.Lines(), store.Incomes()).Where(owner => owner != BudgetView.Joint).ToList();
        History = BudgetForms.History(changes, users, time);
        return changes.Select(change => change.Id).DefaultIfEmpty().Max();
    }
}
