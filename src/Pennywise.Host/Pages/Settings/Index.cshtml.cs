using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Settings;

public sealed class SettingsForm
{
    public string? Buffer { get; set; }
    public string? BillsAccount { get; set; }
    public Dictionary<long, string?> Reserves { get; set; } = [];
    public Dictionary<long, string?> Due { get; set; } = [];
    public long Seen { get; set; }
}

public sealed record ReserveField(BudgetLine Line, string Title, decimal FullYear, ReserveStart? Start);

public sealed record BillField(BudgetLine Line, string Title);

[ExpiredForm]
public sealed class IndexModel(
    BalanceStore balances, BudgetStore budget, TransactionStore transactions, SavedNotices notices, TimeProvider time) : PageModel
{
    public SettingsForm Form { get; private set; } = new();
    public Dictionary<string, string> Errors { get; } = [];
    public Notice? Notice { get; private set; }
    public IReadOnlyList<Account> Accounts { get; private set; } = [];
    public IReadOnlyList<ReserveField> Reserves { get; private set; } = [];
    public IReadOnlyList<BillField> Bills { get; private set; } = [];

    public void OnGet(string? melding, string? fout)
    {
        var seen = balances.Revision;
        Load();
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        Form = Stored(seen);
    }

    public IActionResult OnPost(SettingsForm form)
    {
        Load();
        Form = form;
        if (form.Seen != balances.Revision)
            return Conflict();

        var settings = Read(form);
        if (Errors.Count > 0)
            return Page();

        try
        {
            balances.Save(settings, form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            return Conflict();
        }

        return Redirect($"/instellingen?melding={notices.Add(new Notice(["Opgeslagen."]))}");
    }

    private PotSettings Read(SettingsForm form)
    {
        var buffer = 0m;
        if (Clean(form.Buffer) is null)
            Errors["Buffer"] = "Vul een bedrag in.";
        else if (!Dutch.TryAmount(form.Buffer!, out buffer))
            Errors["Buffer"] = "Dit is geen bedrag. Typ bijvoorbeeld 250,00.";
        else if (buffer < 0)
            Errors["Buffer"] = "Een buffer kan niet onder nul zijn.";

        long? account = null;
        if (Clean(form.BillsAccount) is { } chosen)
        {
            account = Accounts.FirstOrDefault(other => other.Id.ToString(CultureInfo.InvariantCulture) == chosen)?.Id;
            if (account is null)
                Errors["BillsAccount"] = "Kies een rekening uit de lijst.";
        }

        return new PotSettings(buffer, account, ReadReserves(form), ReadDueMonths(form));
    }

    private Dictionary<long, ReserveStart> ReadReserves(SettingsForm form)
    {
        var starts = new Dictionary<long, ReserveStart>();
        foreach (var reserve in Reserves)
        {
            var id = reserve.Line.Id;
            if (!form.Reserves.TryGetValue(id, out var text))
                continue;

            var key = $"Reserve{id}";
            if (Clean(text) is null)
                Errors[key] = "Vul een bedrag in.";
            else if (!Dutch.TryAmount(text!, out var amount))
                Errors[key] = "Dit is geen bedrag. Typ bijvoorbeeld 150,00.";
            else if (amount < 0)
                Errors[key] = "Een bedrag kan niet onder nul zijn.";
            else if (amount == reserve.Start?.Amount)
                continue;
            else if (amount > reserve.FullYear)
                Errors[key] = $"Dit is meer dan een heel jaar. Vul hooguit {Dutch.Euro(reserve.FullYear)} in.";
            else
                starts[id] = new ReserveStart(Today(time), amount);
        }

        return starts;
    }

    private Dictionary<long, int?> ReadDueMonths(SettingsForm form)
    {
        var months = new Dictionary<long, int?>();
        foreach (var bill in Bills)
        {
            var id = bill.Line.Id;
            if (!form.Due.TryGetValue(id, out var text))
                continue;

            if (Clean(text) is null)
                months[id] = null;
            else if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var month) && month is >= 1 and <= 12)
                months[id] = month;
            else
                Errors[$"Due{id}"] = "Kies een maand uit de lijst.";
        }

        return months;
    }

    private SettingsForm Stored(long seen)
    {
        var due = balances.DueMonths();
        return new SettingsForm
        {
            Buffer = Input(balances.Buffer),
            BillsAccount = balances.BillsAccount?.ToString(CultureInfo.InvariantCulture),
            Reserves = Reserves.ToDictionary(
                reserve => reserve.Line.Id, reserve => (string?)Input(reserve.Start?.Amount ?? reserve.FullYear)),
            Due = Bills.Where(bill => due.ContainsKey(bill.Line.Id)).ToDictionary(
                bill => bill.Line.Id, bill => (string?)due[bill.Line.Id].ToString(CultureInfo.InvariantCulture)),
            Seen = seen,
        };
    }

    private PageResult Conflict()
    {
        ModelState.Clear();
        var seen = balances.Revision;
        Load();
        Form = Stored(seen);
        Notice = new Notice(
        [
            "De instellingen zijn gewijzigd terwijl je bezig was. Er is niets opgeslagen.",
            "Je ziet nu wat er is opgeslagen. Vul je wijziging opnieuw in.",
        ]);
        return Page();
    }

    private void Load()
    {
        var today = Today(time);
        var starts = balances.ReserveStarts();
        var paid = transactions.PaidLines();
        var joint = budget.Lines()
            .Where(line => line.Owner == BudgetView.Joint && !(today >= line.StoppedFrom))
            .OrderBy(line => line.Group).ThenBy(line => line.Name).ThenBy(line => line.Part)
            .ToList();

        Accounts = transactions.Accounts();
        Reserves = joint
            .Where(line => line.Kind == LineKind.Reserve)
            .Select(line => new ReserveField(
                line, Title(line), Pennywise.Core.Reserves.FullYear(line, today), starts.GetValueOrDefault(line.Id)))
            .ToList();
        Bills = joint
            .Where(line => Float.NeedsDueMonth(line, today) && !paid.Contains(line.Id))
            .Select(line => new BillField(line, Title(line)))
            .ToList();
    }

    private static string Title(BudgetLine line) => line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
}
