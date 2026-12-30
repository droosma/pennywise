using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Budget;

public sealed class IndexModel(BudgetStore store, ReserveReader reserves, SavedNotices notices, TimeProvider time) : PageModel
{
    public bool Empty { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly Date { get; private set; }
    public string Owner { get; private set; } = BudgetView.Joint;
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public BudgetView View { get; private set; } = null!;
    public List<string> Warnings { get; } = [];
    public Notice? Notice { get; private set; }
    public int Lines { get; private set; }

    public void OnGet(string? datum, string? van, string? melding)
    {
        Notice = notices.Find(melding);
        var lines = store.Lines();
        var incomes = store.Incomes();
        Empty = lines.Count == 0;
        Owners = BudgetView.Owners(lines, incomes);
        Today = BudgetForms.Today(time);
        Date = Today;

        if (!string.IsNullOrEmpty(datum))
        {
            if (DateOnly.TryParseExact(datum, BudgetForms.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                Date = date;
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

        View = BudgetView.Of(lines, incomes, Owner, Date, reserves.Added(lines, Date));
        Lines = lines.Count(line => line.Owner == Owner && line.On(Date) is not null);
    }

    public static string Label(string owner) => owner == BudgetView.Joint ? "Joint" : owner;
}
