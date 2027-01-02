using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class LinePayments(
    TransactionStore transactions, BudgetStore budget, BalanceStore balances, LoanStore loans, TimeProvider time)
{
    public IReadOnlyList<Payment> Read()
    {
        var payments = transactions.Payments();
        var purposes = transactions.Purposes();
        if (purposes.Count == 0)
            return payments;

        var accounts = transactions.Accounts();
        var lent = Loans.Of(payments, accounts, loans.Book(), BudgetForms.Today(time));
        return AccountPurposes.Counted(payments, accounts, purposes, budget.Lines(), balances.BillsAccount,
            transactions.Linked(), Loans.Returned(lent));
    }
}
