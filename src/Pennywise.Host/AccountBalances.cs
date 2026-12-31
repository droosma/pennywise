using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AccountBalances(TransactionStore transactions, BalanceStore balances)
{
    public CountedBalance? On(Account account, IReadOnlyList<Payment> payments, DateOnly date) => BalanceCount.On(
        balances.All(account.Id),
        AccountHistory.Of(account, transactions.Accounts(), payments, transactions.Files().GetValueOrDefault(account.Id) ?? []),
        date);

    public Overview Overview(int? year, DateOnly today) => Pennywise.Core.Overview.Of(
        transactions.Accounts(), transactions.Payments(), transactions.Files(),
        balances.Typed().Select(typed => typed.Balance).ToList(), year, today);
}
