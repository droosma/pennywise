using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Budget;

public sealed record FullReserve(long LineId, string Name, decimal PerMonth);

public sealed class DepositModel(BudgetStore store, BalanceStore balances, ReserveReader reserves, TimeProvider time) : PageModel
{
    public bool Empty { get; private set; }
    public DateOnly Today { get; private set; }
    public DepositOutlook Outlook { get; private set; } = null!;
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public IReadOnlyList<FullReserve> FullNext { get; private set; } = [];
    public IReadOnlyList<string> Unsaid { get; private set; } = [];

    public void OnGet()
    {
        var lines = store.Lines();
        var incomes = store.Incomes();
        Today = BudgetForms.Today(time);
        Empty = lines.Count == 0;
        Outlook = reserves.Outlook(lines, incomes, Today);
        Persons = Outlook.Now.Shares.Concat(Outlook.Next.Shares)
            .Select(share => share.Owner)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        var next = Outlook.Next.Month;
        var added = reserves.Added(lines, next);
        FullNext = lines
            .Where(line => added.TryGetValue(line.Id, out var perMonth) && perMonth == 0m)
            .Select(line => new FullReserve(line.Id, Title(line), line.PerMonth(next)))
            .OrderBy(reserve => reserve.Name, StringComparer.Ordinal)
            .ToList();

        var starts = balances.ReserveStarts();
        Unsaid = balances.BillsAccount is null
            ? []
            : lines
                .Where(line => added.TryGetValue(line.Id, out var perMonth) && perMonth == 0m && !starts.ContainsKey(line.Id))
                .Select(Title)
                .Order(StringComparer.Ordinal)
                .ToList();
    }

    private static string Title(BudgetLine line) => line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
}
