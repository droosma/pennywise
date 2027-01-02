using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages;

public sealed record OwnerExtra(string Owner, IReadOnlyList<SavedLine> Lines);

public sealed record ToCome(
    long PaymentId, BankTransaction Payment, string What, string For, DateOnly Since, decimal Open,
    IReadOnlyList<(BankTransaction Payment, string Who)> Behind);

[ExpiredForm]
public sealed class IndexModel(
    BalanceStore balances, AccountBalances counted, BudgetStore budget, TransactionStore transactions, OpenQuestions questions,
    SavedNotices notices,
    ReserveReader reserves, SettlementStore settlements, BankNames names, DepositReader deposits, TogetherProposals proposals,
    TimeProvider time, ExtraReader extra) : PageModel
{
    private ReserveBook? _book;
    private IReadOnlyList<BudgetLine> _lines = [];

    public ReserveBook Book => _book ??= reserves.Read();
    public PotContents? Pot { get; private set; }
    public IReadOnlyList<ForecastMonth> Forecast { get; private set; } = [];
    public long AccountId { get; private set; }
    public Notice? Notice { get; private set; }
    public Move? Move { get; private set; }
    public IReadOnlyList<ToCome> StillToCome { get; private set; } = [];
    public IReadOnlyList<DepositCell> LateDeposits { get; private set; } = [];
    public IReadOnlyList<StandingOrder> Orders { get; private set; } = [];
    public IReadOnlySet<string> Paying { get; private set; } = new HashSet<string>();

    public IReadOnlyList<OwnerExtra> Extras { get; private set; } = [];

    public string? MonthLink(IReadOnlyList<FloatLine> unknown)
    {
        var today = BudgetForms.Today(time);
        var line = unknown.Select(bill => _lines.Single(line => line.Id == bill.LineId))
            .FirstOrDefault(line => Float.NeedsDueMonth(line, today));
        return line is null ? null : Pennywise.Host.Pages.Budget.IndexModel.RowLink(line, setAside: false);
    }

    public string SetAsideLink(long lineId) =>
        Pennywise.Host.Pages.Budget.IndexModel.RowLink(_lines.Single(line => line.Id == lineId), setAside: true);

    public void OnGet(string? melding, string? fout)
    {
        Notice = fout == "verlopen"
            ? Notice.Expired
            : notices.Find(melding);
        Load();
    }

    private Account? BillsAccount()
    {
        var id = balances.BillsAccount;
        return transactions.Accounts().FirstOrDefault(account => account.Id == id);
    }

    private void ReadStillToCome()
    {
        var open = settlements.Open();
        if (open.Count == 0)
            return;

        var payments = transactions.Payments().ToDictionary(payment => payment.Id, payment => payment.Transaction);
        var naming = names.Read();
        StillToCome = open
            .Select(advance => new ToCome(
                advance.PaymentId, payments[advance.PaymentId], naming.Of(payments[advance.PaymentId]).Title, advance.For, advance.Date,
                advance.Amount - advance.Back, settlements.Behind(advance.Id).Select(id => (payments[id], naming.Of(payments[id]).Title)).ToList()))
            .ToList();
    }

    private void ReadDeposits()
    {
        var paid = deposits.Paid();
        if (paid.Count == 0)
            return;

        var today = BudgetForms.Today(time);
        var should = deposits.Should();
        var known = paid.Select(deposit => deposit.Person).ToHashSet();
        Paying = known;
        var proposed = proposals.Read();
        var waiting = proposed.Deposits
            .SelectMany(person => person.Deposits)
            .Select(deposit => (deposit.Person, deposit.Month))
            .ToHashSet();
        var household = Book.Months;
        var month = household.Of(today);
        LateDeposits = DepositLedger.Year(month.Year, paid, should, today, household)
            .Where(cell => cell.Month == month && cell.Late && known.Contains(cell.Person)
                && !waiting.Contains((cell.Person, cell.Month)))
            .ToList();
        Orders = DepositLedger.StandingOrders(proposed.Arrived(paid), should, today, household);
    }

    private void ReadExtras(IReadOnlyList<BudgetLine> lines)
    {
        var today = BudgetForms.Today(time);
        var states = Book.On(lines, today);
        var added = Book.Added(lines, today);
        var asked = budget.ToAsk();
        Extras = lines.Select(line => line.Owner).Distinct()
            .OrderBy(owner => owner == BudgetView.Joint ? 0 : 1)
            .ThenBy(owner => owner, StringComparer.Ordinal)
            .Select(owner => new OwnerExtra(owner,
                SavedFor.LinesOf(lines, owner, today, states, added, Book.Months)
                    .Where(line => line.Extra > 0 && !asked.Contains(line.Id))
                    .ToList()))
            .Where(owner => owner.Lines.Count > 0)
            .ToList();
    }

    private void Load()
    {
        ReadDeposits();
        ReadStillToCome();
        var lines = _lines = budget.Lines();
        ReadExtras(lines);
        if (lines.Count == 0 || BillsAccount() is not { } account)
            return;

        var input = new PotInput(account, counted.On(account, transactions.Payments(), BudgetForms.Today(time)), balances.Buffer, lines, Book.Payments,
            balances.DueMonths(), Book.Starts, questions.ToDo(), proposals.Read().Count, questions.Ready(), Book.Months,
            Book.Moved, extra.Transfers()
                .Where(expected => expected.Transfer.Pending && expected.Transfer.FromAccountId == account.Id)
                .Select(expected => new Leaving(expected.To, expected.Transfer.Amount))
                .ToList());
        AccountId = account.Id;
        var today = BudgetForms.Today(time);
        Pot = Pots.Contents(input, today);
        Forecast = Forecasts.Next12(Pot, lines, new DepositInput(Book.On(lines, today)), today);
        Move = counted.Move(account, lines, Book.Payments, today);
    }
}
