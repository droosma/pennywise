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
            Errors["Owner"] = "Kies van wie het inkomen is.";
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
            "Opgeslagen.",
            $"Je typte “{Form.Amount!.Trim()}”. Gelezen als {Dutch.Euro(amount)} per maand.",
            $"Dit verandert de periode {Period(from, next)}.",
        };
        if (next is { } date)
        {
            var later = Shares.Current(after, date).Single(income => income.Owner == owner);
            lines.Add($"Vanaf {Dutch.Date(date)} geldt {Dutch.Euro(later.Amount)} per maand.");
        }
        lines.Add($"Verschil voor {owner}: {Dutch.Change(perMonth)} per maand, {Dutch.Change(perMonth * 12)} per jaar.");
        lines.Add($"Verschil voor het totale inkomen: {Dutch.Change(perMonth)} per maand, {Dutch.Change(perMonth * 12)} per jaar.");
        lines.Add($"Het totale inkomen is dan {Dutch.Euro(total)} per maand, {Dutch.Euro(total * 12)} per jaar.");

        return new Notice(lines, new NoticeLink($"Bekijk de verdeling op {Dutch.Date(from)}", $"/budget?datum={Input(from)}"));
    }

    private PageResult Conflict(long seen)
    {
        var last = History[0];
        Notice = new Notice(
        [
            $"{last.Who} heeft een inkomen gewijzigd terwijl je bezig was. Er is niets opgeslagen.",
            $"{last.What}.",
            "Controleer wat je had ingevuld en sla opnieuw op als het nog klopt.",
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
