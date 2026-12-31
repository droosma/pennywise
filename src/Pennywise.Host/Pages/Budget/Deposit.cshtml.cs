using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Budget;

public sealed record FullReserve(long LineId, string Name, decimal PerMonth);

public sealed record MissingCosts(string Person, DateOnly Month, decimal Amount, IReadOnlyList<OwnCostLine> Lines);

public sealed class DepositModel(BudgetStore store, ReserveReader reserves, TimeProvider time) : PageModel
{
    public bool Empty { get; private set; }
    public DateOnly Today { get; private set; }
    public DepositOutlook Outlook { get; private set; } = null!;
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public IReadOnlyList<FullReserve> FullNext { get; private set; } = [];
    public IReadOnlyList<string> Unsaid { get; private set; } = [];
    public IReadOnlyList<MissingCosts> Missing { get; private set; } = [];

    public void OnGet()
    {
        var lines = store.Lines();
        var incomes = store.Incomes();
        Today = BudgetForms.Today(time);
        Empty = lines.Count == 0;
        var book = reserves.Read();
        Outlook = book.Outlook(lines, incomes, Today);
        Persons = Outlook.Now.Shares.Concat(Outlook.Next.Shares)
            .Select(share => share.Owner)
            .Concat(Outlook.Now.Own.Concat(Outlook.Next.Own).Select(costs => costs.Owner))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Missing = new[] { Outlook.Now, Outlook.Next }
            .SelectMany(month => month.Own.Select(costs => Short(month, costs, book.Payments)))
            .OfType<MissingCosts>()
            .ToList();

        var next = Outlook.Next.Month;
        var added = book.Added(lines, next);
        FullNext = lines
            .Where(line => added.TryGetValue(line.Id, out var perMonth) && perMonth == 0m)
            .Select(line => new FullReserve(line.Id, line.Title, line.PerMonth(next)))
            .OrderBy(reserve => reserve.Name, StringComparer.Ordinal)
            .ToList();

        var starts = book.Starts;
        Unsaid = !book.UnsaidIsFull
            ? []
            : lines
                .Where(line => added.TryGetValue(line.Id, out var perMonth) && perMonth == 0m && !starts.ContainsKey(line.Id))
                .Select(line => line.Title)
                .Order(StringComparer.Ordinal)
                .ToList();
    }

    private static MissingCosts? Short(DepositMonth month, OwnCosts costs, IReadOnlyList<Payment> payments)
    {
        var cameIn = payments
            .SelectMany(payment => payment.Parts)
            .Where(part => part.DepositPerson == costs.Owner && part.DepositMonth == month.Month)
            .Sum(part => part.Amount);
        var should = month.Should(costs.Owner);
        var lines = costs.Missing(cameIn, should);
        return lines.Count == 0 ? null : new MissingCosts(costs.Owner, month.Month, should - cameIn, lines);
    }
}
