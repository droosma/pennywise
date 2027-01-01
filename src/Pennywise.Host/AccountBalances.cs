using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AccountBalances(TransactionStore transactions, BalanceStore balances, BudgetStore budget)
{
    public CountedBalance? On(Account account, IReadOnlyList<Payment> payments, DateOnly date) => BalanceCount.On(
        balances.All(account.Id),
        AccountHistory.Of(account, transactions.Accounts(), payments, transactions.Files().GetValueOrDefault(account.Id) ?? []),
        date);

    public Move? Move(
        Account savings, IReadOnlyList<BudgetLine> lines, IReadOnlyList<Payment> payments, DateOnly today)
    {
        var accounts = transactions.Accounts();
        var files = transactions.Files();
        AccountState State(Account account) => new(account, balances.All(account.Id),
            AccountHistory.Of(account, accounts, payments, files.GetValueOrDefault(account.Id) ?? []));
        var joint = accounts.Where(account => account.Kind == AccountKind.Joint).Select(State).ToList();
        return Moves.For(new MoveInput(joint, State(savings), balances.StaysSet(), lines, payments,
            transactions.Linked(), balances.DueMonths(), budget.Calendar()), today);
    }

    public Overview Overview(int? year, DateOnly today) => Pennywise.Core.Overview.Of(
        transactions.Accounts(), transactions.Payments(), transactions.Files(),
        balances.Typed().Select(typed => typed.Balance).ToList(), year, today);
}
