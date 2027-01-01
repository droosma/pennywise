using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record OwnAccountState(
    IReadOnlyList<Payment> Payments, IReadOnlyList<Account> Known, IReadOnlyList<OwnAccountGuess> Guesses)
{
    public IReadOnlyList<StoredTransaction> Stored => Payments
        .Where(payment => !CardRepayments.Concerns(payment, Known))
        .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
        .ToList();

    public OwnAccountGuess? Describe(string number) => OwnAccounts.Describe(Stored, Known, number);

    public IReadOnlySet<string> Candidates() => OwnAccounts.Candidates(Stored, Known);
}

public sealed class OwnAccountGuesses(TransactionStore transactions, BalanceStore balances)
{
    public OwnAccountState Read()
    {
        var payments = transactions.Payments();
        var known = transactions.Accounts();
        var refused = transactions.NotOwnAccounts();
        var state = new OwnAccountState(payments, known, []);
        return state with
        {
            Guesses = OwnAccounts.Suggest(state.Stored, known, balances.BillsAccount).Where(guess => !refused.Contains(guess.Number)).ToList(),
        };
    }
}
