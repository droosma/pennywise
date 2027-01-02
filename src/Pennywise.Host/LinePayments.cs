using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class LinePayments(TransactionStore transactions, BudgetStore budget, BalanceStore balances, ExtraStore extra)
{
    public IReadOnlyList<Payment> Read()
    {
        var payments = transactions.Payments();
        var purposes = transactions.Purposes();
        return purposes.Count == 0
            ? payments
            : AccountPurposes.Counted(payments, transactions.Accounts(), purposes, budget.Lines(), balances.BillsAccount,
                transactions.Linked(), ExtraMoves.Claimed(extra.All(), payments, transactions.Accounts()));
    }
}
