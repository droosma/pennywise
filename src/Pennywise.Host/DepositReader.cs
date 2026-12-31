using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class DepositReader(
    BudgetStore budget, ReserveReader reserves, TransactionStore transactions, Users users)
{
    public IReadOnlyList<string> Persons() => users.Persons()
        .Concat(budget.Incomes().Select(income => income.Owner))
        .Where(person => person != BudgetView.Joint)
        .Distinct()
        .Order(StringComparer.Ordinal)
        .ToList();

    public Func<DateOnly, IReadOnlyList<Share>> Shares()
    {
        var lines = budget.Lines();
        var incomes = budget.Incomes();
        var book = reserves.Read();
        var known = new Dictionary<DateOnly, IReadOnlyList<Share>>();
        return month =>
        {
            if (!known.TryGetValue(month, out var shares))
                known[month] = shares = Deposits.For(month, lines, book.ForDeposit(lines, month), incomes).Shares;

            return shares;
        };
    }

    public IReadOnlyList<PaidDeposit> Paid() => transactions.Payments()
        .SelectMany(payment => payment.Parts
            .Where(part => part.DepositPerson is not null)
            .Select(part => new PaidDeposit(part.DepositPerson!, part.DepositMonth!.Value,
                new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))))
        .ToList();

    public IReadOnlyList<FoundDeposit> Find(IEnumerable<long> open) => DepositFind.Among(
        transactions.Payments()
            .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
            .ToList(),
        open, transactions.Accounts(), transactions.PersonAccounts(), Persons(), Shares());
}
