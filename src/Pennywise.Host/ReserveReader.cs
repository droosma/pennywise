using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record DepositOutlook(DepositMonth Now, DepositMonth Next)
{
    public bool Differs => Now.Total != Next.Total
        || !Now.Shares.Select(share => (share.Owner, share.PerMonth))
            .SequenceEqual(Next.Shares.Select(share => (share.Owner, share.PerMonth)));
}

public sealed class ReserveReader(BalanceStore balances, TransactionStore transactions)
{
    public IReadOnlyDictionary<long, ReserveState> On(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Reserves.States(lines, transactions.Payments(), balances.ReserveHistory(), balances.BillsAccount is not null, date);

    public IReadOnlyDictionary<long, ReserveState> ForDeposit(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        On(lines, Deposits.ReserveDate(date));

    public IReadOnlyDictionary<long, decimal> Added(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Deposits.Added(lines, ForDeposit(lines, date), date);

    public IReadOnlySet<long> Holding(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Deposits.Holding(lines, ForDeposit(lines, date), date);

    public DepositOutlook Outlook(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Income> incomes, DateOnly today)
    {
        var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        var reserves = ForDeposit(lines, today);
        return new DepositOutlook(
            Deposits.For(today, lines, reserves, incomes),
            Deposits.For(nextMonth, lines, ForDeposit(lines, nextMonth), incomes, new DepositBasis(today, reserves, transactions.Payments())));
    }
}
