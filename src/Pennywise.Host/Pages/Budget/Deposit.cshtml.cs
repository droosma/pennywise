using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Budget;

public sealed record FullReserve(long LineId, string Name, decimal PerMonth);

public sealed record MissingCosts(string Person, DateOnly Month, decimal Amount, IReadOnlyList<OwnCostLine> Lines);

[ExpiredForm]
public sealed class DepositModel(
    BudgetStore store, ReserveReader reserves, DepositReader deposits, TogetherProposals proposals, BankNames names,
    SavedNotices notices, TimeProvider time)
    : PageModel
{
    private const string Address = "/budget/inleg";

    public Notice? Notice { get; private set; }
    public HouseholdMonths Months { get; private set; } = HouseholdMonths.Calendar;

    public bool Empty { get; private set; }
    public Naming Naming { get; private set; } = null!;
    public DateOnly Today { get; private set; }
    public DepositOutlook Outlook { get; private set; } = null!;
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public IReadOnlyList<FullReserve> FullNext { get; private set; } = [];
    public IReadOnlyList<string> Unsaid { get; private set; } = [];
    public string? SetAsideLink { get; private set; }
    public IReadOnlyList<MissingCosts> Missing { get; private set; } = [];
    public int Year { get; private set; }
    public IReadOnlyList<int> Years { get; private set; } = [];
    public IReadOnlyList<DepositCell> Cells { get; private set; } = [];
    public IReadOnlyList<DepositTotal> Totals { get; private set; } = [];
    public IReadOnlyList<StandingOrder> Orders { get; private set; } = [];
    public IReadOnlySet<(string Person, DateOnly Month)> Waiting { get; private set; } =
        new HashSet<(string, DateOnly)>();

    public IActionResult OnPost(string? day)
    {
        if (!int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var chosen) || !HouseholdMonths.IsDay(chosen))
            return Back(Host.Notice.Refused(["Choose a day from 1 to 28, or the last day. Nothing is changed."]));

        if (chosen == store.Calendar().Day)
            return Back(new Notice(["Saved. Nothing changed."]));

        var change = store.SetMonthStart(chosen, CurrentUser.From(User)!.Id);
        return Back(new Notice([Started(new HouseholdMonths(chosen))])
        {
            Undo = new PostedUndo($"{Address}?handler=Undo",
                new Dictionary<string, string> { ["change"] = change.ToString(CultureInfo.InvariantCulture) }),
        });
    }

    public IActionResult OnPostUndo(long change)
    {
        try
        {
            store.UndoMonthStart(change, CurrentUser.From(User)!.Id);
        }
        catch (ChangedMeanwhileException)
        {
            return Back(Host.Notice.Refused(["The day was changed again after this. Nothing is undone."]));
        }

        return Back(new Notice([Started(store.Calendar())]));
    }

    private RedirectResult Back(Notice notice) => Redirect($"{Address}?melding={notices.Add(notice)}");

    private string Started(HouseholdMonths months)
    {
        var today = BudgetForms.Today(time);
        return $"The new month started on {Dutch.Day(months.StartOf(months.Of(today)))}. " +
            $"The next one starts on {Dutch.Day(months.NextStartAfter(today))}.";
    }

    public void OnGet(int? jaar, string? melding, string? fout)
    {
        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        Months = store.Calendar();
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
        ReadCameIn(jaar);

        var next = Outlook.Next.Month;
        var added = book.AddedFor(lines, next);
        FullNext = lines
            .Where(line => added.TryGetValue(line.Id, out var perMonth) && perMonth == 0m)
            .Select(line => new FullReserve(line.Id, line.Title, line.PerMonth(next)))
            .OrderBy(reserve => reserve.Name, StringComparer.Ordinal)
            .ToList();

        var starts = book.Starts;
        var unsaid = !book.UnsaidIsFull
            ? []
            : lines
                .Where(line => added.TryGetValue(line.Id, out var perMonth) && perMonth == 0m && !starts.ContainsKey(line.Id))
                .OrderBy(line => line.Title, StringComparer.Ordinal)
                .ToList();
        Unsaid = unsaid.Select(line => line.Title).ToList();
        SetAsideLink = unsaid.Count == 0 ? null : IndexModel.RowLink(unsaid[0], setAside: true);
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

    private void ReadCameIn(int? asked)
    {
        Naming = names.Read();
        var paid = deposits.Paid();
        var should = deposits.Should();
        var household = store.Calendar();
        var current = household.Of(Today);
        var years = paid.Select(deposit => deposit.Month.Year).Append(current.Year).ToList();
        Years = Enumerable.Range(years.Min(), years.Max() - years.Min() + 1).ToList();
        Year = asked is { } year && Years.Contains(year) ? year : current.Year;
        Cells = DepositLedger.Year(Year, paid, should, Today, household);
        Totals = DepositLedger.Totals(Cells);
        var proposed = proposals.Read();
        Orders = DepositLedger.StandingOrders(proposed.Arrived(paid), should, Today, household);
        Waiting = proposed.Deposits
            .SelectMany(person => person.Deposits)
            .Select(deposit => (deposit.Person, deposit.Month))
            .ToHashSet();
    }
}
