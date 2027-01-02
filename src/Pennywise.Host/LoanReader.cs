using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record LoanView(
    IReadOnlyList<Payment> Payments, IReadOnlyList<Account> Accounts, IReadOnlyList<Lent> Loans,
    IReadOnlyList<RepaymentGuess> Guesses, IReadOnlyList<EarlierLoan> Earlier,
    IReadOnlyList<TransferLoanGuess> FromTransfers, IReadOnlyList<MovedMoney> Lendable, Naming Naming,
    IReadOnlyList<BudgetLine> Lines, DateOnly Today)
{
    public IReadOnlyList<Lent> Open => Loans.Where(lent => lent.Open > 0m).ToList();

    public IReadOnlyList<(Account Account, decimal Sum, IReadOnlyList<Lent> Loans)> PerLender => Open
        .GroupBy(lent => lent.Lender)
        .Select(one => (Accounts.Single(account => account.Id == one.Key), one.Sum(lent => lent.Open),
            (IReadOnlyList<Lent>)one.ToList()))
        .OrderByDescending(one => one.Item2)
        .ToList();

    public int Questions => Guesses.Count + Earlier.Count + FromTransfers.Count;

    public string Account(long id) => Accounts.Single(account => account.Id == id).Name;

    public string? ComesBackFrom(Lent lent) => lent.Loan.ComesBackFrom is { } id ? Account(id) : null;

    public string Who(Payment payment) => Naming.Of(payment.Transaction).Title;

    public string What(Payment payment)
    {
        if (payment.Parts.Select(part => part.Event?.Name).FirstOrDefault(name => name is not null) is { } held)
            return held;

        var names = payment.Parts
            .Select(part => Lines.FirstOrDefault(line => line.Id == part.LineId)?.Name)
            .OfType<string>()
            .Distinct()
            .ToList();
        return names.Count > 0 ? string.Join(" and ", names) : Who(payment);
    }

    public string What(Lent lent) => lent.Loan.Name
        ?? (lent.Costs.Count > 0
            ? string.Join(" and ", lent.Costs.Select(What).Distinct())
            : Who(lent.Borrowed!.Row));

    public decimal LentFrom(long accountId) => Open.Where(lent => lent.Lender == accountId).Sum(lent => lent.Open);

    public IReadOnlyList<PotLoan> InPot(long accountId) => Open
        .Where(lent => lent.Lender == accountId)
        .Select(lent => new PotLoan(lent.Id, What(lent), ComesBackFrom(lent), lent.Open))
        .ToList();
}

public sealed class LoanReader(
    TransactionStore transactions, BudgetStore budget, LoanStore loans, BankNames names, TimeProvider time)
{
    public LoanView Read()
    {
        var payments = transactions.Payments();
        var accounts = transactions.Accounts();
        var today = BudgetForms.Today(time);
        var book = loans.Book();
        var lent = Core.Loans.Of(payments, accounts, book, today);
        var lines = budget.Lines();
        var guesses = Core.Loans.Suggest(payments, accounts, lent, book, today);
        var earlier = Core.Loans.Earlier(payments, accounts, lines, book, guesses, today);
        return new LoanView(payments, accounts, lent, guesses, earlier,
            Core.Loans.FromTransfers(payments, accounts, lines, book, today),
            Core.Loans.Lendable(payments, accounts, book, today), names.Read(), lines, today);
    }
}
