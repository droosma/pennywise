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

    public Func<BankTransaction, IReadOnlyList<string>> Payers()
    {
        var known = DepositFind.Known(transactions.Accounts(), transactions.PersonAccounts());
        var persons = Persons();
        var surnames = DepositFind.Surnames(
            SignIns(), transactions.Payments().Select(payment => payment.Transaction), transactions.Accounts());
        return row => DepositFind.Payers(row, known, persons, surnames);
    }

    public IReadOnlyList<string> WhoPaid(long accountId, BankTransaction row)
    {
        var accounts = transactions.Accounts();
        var other = Account.Normalize(row.CounterAccount);
        var own = accounts.FirstOrDefault(account => account.Id == accountId && account.Owner != BudgetView.Joint)
            ?? accounts.FirstOrDefault(account => account.Owner != BudgetView.Joint && Account.Normalize(account.Number) == other);
        return own is null ? Payers()(row) : [own.Owner];
    }

    private IEnumerable<string> SignIns() => users.All().Where(user => user.Person is not null).Select(user => user.Name);

    public Func<DateOnly, IReadOnlyList<Share>> Should()
    {
        var months = Months();
        return month =>
        {
            var deposit = months(month);
            return deposit.Shares
                .Select(share => share with { PerMonth = deposit.Should(share.Owner) })
                .Concat(deposit.Own
                    .Where(costs => deposit.Shares.All(share => share.Owner != costs.Owner))
                    .Select(costs => new Share(costs.Owner, 0, costs.PerMonth)))
                .ToList();
        };
    }

    private Func<DateOnly, DepositMonth> Months()
    {
        var lines = budget.Lines();
        var incomes = budget.Incomes();
        var book = reserves.Read();
        var household = book.Months;
        var known = new Dictionary<DateOnly, DepositMonth>();
        return month =>
        {
            if (!known.TryGetValue(month, out var deposit))
                known[month] = deposit = Deposits.For(month, lines, book.ForDeposit(lines, month), incomes);

            return deposit;
        };
    }

    public IReadOnlyList<PaidDeposit> Paid() => transactions.Payments()
        .SelectMany(payment => payment.Parts
            .Where(part => part.DepositPerson is not null)
            .Select(part => new PaidDeposit(part.DepositPerson!, part.DepositMonth!.Value,
                new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))))
        .ToList();

    public IReadOnlyList<FoundDeposit> Find(IEnumerable<long> open)
    {
        var months = Months();
        return DepositFind.Among(
            transactions.Payments()
                .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
                .ToList(),
            open, transactions.Accounts(), transactions.PersonAccounts(), Persons(), SignIns(),
            month => months(month).Shares, month => months(month).Own, budget.Calendar());
    }
}
