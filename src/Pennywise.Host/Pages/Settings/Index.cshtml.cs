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
    public Dictionary<long, string?> Reserves { get; set; } = [];
    public Dictionary<long, string?> Due { get; set; } = [];
    public Dictionary<long, string?> Opened { get; set; } = [];
    public List<long> Confirmed { get; set; } = [];
    public long Seen { get; set; }
}

public sealed record ReserveField(BudgetLine Line, string Title, decimal FullYear, ReserveStart? Start, decimal Held);

public sealed record BillField(BudgetLine Line, string Title);

[ExpiredForm]
public sealed class IndexModel(
    BalanceStore balances, BudgetStore budget, TransactionStore transactions, SavedNotices notices, TimeProvider time,
    LinePayments lineCounts) : PageModel
{
    public SettingsForm Form { get; private set; } = new();
    public Dictionary<string, string> Errors { get; } = [];
    public Notice? Notice { get; private set; }
    public IReadOnlyList<ReserveField> Reserves { get; private set; } = [];
    public IReadOnlyList<BillField> Bills { get; private set; } = [];
    public string? WaitsOn => AccountForm.Bills(transactions, balances)?.Name;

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

        if (settings.Buffer == balances.Buffer && settings.ReserveStarts.Count == 0 && settings.DueMonths.Count == 0)
            return Redirected(Host.Notice.Refused(["Nothing changed."]));

        try
        {
            balances.Save(settings, form.Seen);
        }
        catch (ChangedMeanwhileException)
        {
            return Conflict();
        }

        return Saved("Saved.");
    }

    private RedirectResult Saved(string message) =>
        Redirected(new Notice([message]));

    private RedirectResult Redirected(Notice notice) => Redirect($"/instellingen?melding={notices.Add(notice)}");

    private PotSettings Read(SettingsForm form)
    {
        var buffer = 0m;
        if (Clean(form.Buffer) is null)
            Errors["Buffer"] = "Enter an amount.";
        else if (!Dutch.TryAmount(form.Buffer!, out buffer))
            Errors["Buffer"] = "This is not an amount. Type for example 250,00.";
        else if (buffer < 0)
            Errors["Buffer"] = "A buffer cannot be below zero.";

        return new PotSettings(buffer, ReadReserves(form), ReadDueMonths(form));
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
                Errors[key] = "Enter an amount.";
            else if (!Dutch.TryAmount(text!, out var amount))
                Errors[key] = "This is not an amount. Type for example 150,00.";
            else if (amount < 0)
                Errors[key] = "An amount cannot be below zero.";
            else if (!Confirms(form, reserve) && amount == Opened(form, reserve))
                continue;
            else if (amount > reserve.FullYear)
                Errors[key] = $"This is more than a full year. Enter at most {Dutch.Euro(reserve.FullYear)}.";
            else
                starts[id] = new ReserveStart(Today(time), amount);
        }

        return starts;
    }

    private static bool Confirms(SettingsForm form, ReserveField reserve) =>
        reserve.Start is null && form.Confirmed.Contains(reserve.Line.Id);

    private static decimal? Opened(SettingsForm form, ReserveField reserve) =>
        Dutch.TryAmount(form.Opened.GetValueOrDefault(reserve.Line.Id) ?? "", out var opened) ? opened : reserve.Start?.Amount;

    private Dictionary<long, int?> ReadDueMonths(SettingsForm form)
    {
        var stored = balances.DueMonths();
        var months = new Dictionary<long, int?>();
        foreach (var bill in Bills)
        {
            var id = bill.Line.Id;
            if (!form.Due.TryGetValue(id, out var text))
                continue;

            int? chosen = null;
            if (Clean(text) is not null)
            {
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var month) || month is < 1 or > 12)
                {
                    Errors[$"Due{id}"] = "Choose a month from the list.";
                    continue;
                }

                chosen = month;
            }

            if (chosen != (stored.TryGetValue(id, out var known) ? known : null))
                months[id] = chosen;
        }

        return months;
    }

    private SettingsForm Stored(long seen)
    {
        var due = balances.DueMonths();
        var reserves = Reserves.ToDictionary(reserve => reserve.Line.Id, reserve => (string?)Input(reserve.Held));
        return new SettingsForm
        {
            Buffer = Input(balances.Buffer),
            Reserves = reserves,
            Opened = new(reserves),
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
        Notice = Host.Notice.Refused(
        [
            "The settings were changed while you were busy. Nothing is saved.",
            "You now see what is saved. Enter your change again.",
        ]);
        return Page();
    }

    private void Load()
    {
        var today = Today(time);
        var starts = balances.ReserveStarts();
        var counted = lineCounts.Read();
        var paid = transactions.PaidLines().Concat(counted.SelectMany(payment => payment.Parts)
            .Where(part => part.LineId is not null && part.Amount < 0)
            .Select(part => part.LineId!.Value))
            .ToHashSet();
        var joint = budget.Lines()
            .Where(line => line.PaidFromJoint && !(today >= line.StoppedFrom))
            .OrderBy(line => line.Group).ThenBy(line => line.Name).ThenBy(line => line.Part)
            .ToList();

        var payments = counted.Where(payment => payment.Transaction.Date <= today).ToList();
        Reserves = joint
            .Where(line => line.Kind == LineKind.Reserve)
            .Select(line => Reserve(line, starts.GetValueOrDefault(line.Id), payments, today))
            .ToList();
        Bills = joint
            .Where(line => Float.NeedsDueMonth(line, today) && !paid.Contains(line.Id))
            .Select(line => new BillField(line, line.Title))
            .ToList();
    }

    private static ReserveField Reserve(BudgetLine line, ReserveStart? known, IReadOnlyList<Payment> payments, DateOnly today)
    {
        var spent = payments
            .SelectMany(payment => payment.Parts
                .Where(part => part.LineId == line.Id)
                .Select(part => (payment.Transaction.Date, -part.Amount)))
            .ToList();
        var start = Pennywise.Core.Reserves.StartOf(line, known, spent, today);
        var balance = Pennywise.Core.Reserves.On(line, start.Date, start.Amount, spent, today).Balance;
        var held = known?.Amount ?? Math.Floor(balance * 100) / 100;

        return new ReserveField(line, line.Title, Pennywise.Core.Reserves.FullYear(line, today), known, held);
    }
}
