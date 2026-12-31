using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class TogetherProposals(TransactionStore transactions, SettlementStore settlements, BalanceStore balances)
{
    public TogetherList Read() => Settlements.Propose(
        transactions.Payments(), settlements.Members(), settlements.Open(), transactions.Accounts(),
        balances.BillsAccount, settlements.Declined());
}

public sealed record SavedTogether(
    IReadOnlyList<long> Groups, IReadOnlyList<string> Declined, IReadOnlyList<string> Lines);

public sealed class SavedSettlements : Kept<SavedTogether>;
