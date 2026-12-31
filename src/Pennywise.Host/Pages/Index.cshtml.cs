using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages;

public sealed record ToCome(
    long PaymentId, BankTransaction Payment, string What, string For, DateOnly Since, decimal Open,
    IReadOnlyList<(BankTransaction Payment, string Who)> Behind);

[ExpiredForm]
public sealed class IndexModel(
    BalanceStore balances, BudgetStore budget, TransactionStore transactions, OpenQuestions questions, SavedNotices notices,
    ReserveReader reserves, SettlementStore settlements, BankNames names, DepositReader deposits, TogetherProposals proposals,
    TimeProvider time) : PageModel
{
    private ReserveBook? _book;

    public ReserveBook Book => _book ??= reserves.Read();
    public PotContents? Pot { get; private set; }
    public IReadOnlyList<ForecastMonth> Forecast { get; private set; } = [];
    public long AccountId { get; private set; }
    public Notice? Notice { get; private set; }
    public string? Typed { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyList<ToCome> StillToCome { get; private set; } = [];
    public IReadOnlyList<DepositCell> LateDeposits { get; private set; } = [];
    public IReadOnlyList<StandingOrder> Orders { get; private set; } = [];

    public void OnGet(string? melding, string? fout)
    {
        Notice = fout == "verlopen"
            ? new Notice(["The page had expired, so nothing is saved. Try again."])
            : notices.Find(melding);
        Load();
    }

    public IActionResult OnPostBalance(string? balance)
    {
        if (BillsAccount() is not { } account)
            return Redirect("/");

        if (BudgetForms.Clean(balance) is null)
            Error = "Type an amount.";
        else if (!Dutch.TryAmount(balance!, out var amount))
            Error = "This is not an amount. Type for example 1.234,50.";
        else
        {
            var today = BudgetForms.Today(time);
            balances.Add(new Balance(account.Id, today, amount, CurrentUser.From(User)!.Id));
            var key = notices.Add(new Notice([$"Saved: a balance of {Dutch.Euro(amount)} on {Dutch.Date(today)}."]));
            return Redirect($"/?melding={key}");
        }

        Typed = balance;
        Load();
        return Page();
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
        var proposed = proposals.Read();
        var waiting = proposed.Deposits
            .SelectMany(person => person.Deposits)
            .Select(deposit => (deposit.Person, deposit.Month))
            .ToHashSet();
        var month = new DateOnly(today.Year, today.Month, 1);
        LateDeposits = DepositLedger.Year(today.Year, paid, should, today)
            .Where(cell => cell.Month == month && cell.Late && known.Contains(cell.Person)
                && !waiting.Contains((cell.Person, cell.Month)))
            .ToList();
        Orders = DepositLedger.StandingOrders(proposed.Arrived(paid), should, today);
    }

    private void Load()
    {
        ReadDeposits();
        ReadStillToCome();
        var lines = budget.Lines();
        if (lines.Count == 0 || BillsAccount() is not { } account)
            return;

        var input = new PotInput(account, balances.Last(account.Id), balances.Buffer, lines, Book.Payments,
            balances.DueMonths(), Book.Starts, questions.Count(), proposals.Read().Count, questions.Ready());
        AccountId = account.Id;
        var today = BudgetForms.Today(time);
        Pot = Pots.Contents(input, today);
        Forecast = Forecasts.Next12(Pot, lines, new DepositInput(Book.On(lines, today)), today);
    }
}
