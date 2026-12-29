using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Budget;

public sealed class IndexModel(BudgetStore store, TimeProvider time) : PageModel
{
    public const string DateFormat = "yyyy-MM-dd";

    public bool Empty { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly Date { get; private set; }
    public string Owner { get; private set; } = BudgetView.Joint;
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public BudgetView View { get; private set; } = null!;
    public List<string> Warnings { get; } = [];

    public void OnGet(string? datum, string? van)
    {
        var lines = store.Lines();
        var incomes = store.Incomes();
        Empty = lines.Count == 0;
        Owners = BudgetView.Owners(lines, incomes);
        Today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        Date = Today;

        if (!string.IsNullOrEmpty(datum))
        {
            if (DateOnly.TryParseExact(datum, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                Date = date;
            else
                Warnings.Add($"Die datum klopt niet: “{datum}”. Je ziet het budget van vandaag.");
        }

        if (!string.IsNullOrEmpty(van))
        {
            if (Owners.Contains(van))
                Owner = van;
            else
                Warnings.Add($"Er is geen budget van “{van}”. Je ziet het gezamenlijke budget.");
        }

        View = BudgetView.Of(lines, incomes, Owner, Date);
    }

    public static string Label(string owner) => owner == BudgetView.Joint ? "Gezamenlijk" : owner;
}
