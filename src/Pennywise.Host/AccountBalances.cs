using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AccountBalances(TransactionStore transactions, BalanceStore balances)
{
    public CountedBalance? On(Account account, IReadOnlyList<Payment> payments, DateOnly date) => BalanceCount.On(
        balances.All(account.Id),
        AccountHistory.Of(account, transactions.Accounts(), payments, transactions.Files().GetValueOrDefault(account.Id) ?? []),
        date);

    public Move? Move(
        Account savings, decimal? savingsBalance, IReadOnlyList<BudgetLine> lines, IReadOnlyList<Payment> payments,
        DateOnly today)
    {
        var accounts = transactions.Accounts();
        var files = transactions.Files();
        var joint = accounts
            .Where(account => account.Kind == AccountKind.Joint)
            .Select(account => new JointAccountState(account, balances.All(account.Id),
                AccountHistory.Of(account, accounts, payments, files.GetValueOrDefault(account.Id) ?? [])))
            .ToList();
        return Moves.For(new MoveInput(joint, savings, savingsBalance, balances.Stays, lines, payments,
            transactions.Linked(), balances.DueMonths()), today);
    }

    public Overview Overview(int? year, DateOnly today) => Pennywise.Core.Overview.Of(
        transactions.Accounts(), transactions.Payments(), transactions.Files(),
        balances.Typed().Select(typed => typed.Balance).ToList(), year, today);
}
