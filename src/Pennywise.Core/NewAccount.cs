namespace Pennywise.Core;

public static class NewAccount
{
    public static string Name(string bank, string number) => $"{bank} {OwnAccounts.LastFour(number)}";

    public static AccountKind? Kind(
        string number, IReadOnlyList<StoredTransaction> transactions, IReadOnlyList<Account> known)
    {
        var joint = known.Where(account => account.Kind == AccountKind.Joint).Select(account => account.Id).ToHashSet();
        var paidWithJoint = transactions.Any(stored => joint.Contains(stored.AccountId)
            && Account.Normalize(stored.Transaction.CounterAccount) == number);
        if (!paidWithJoint)
            return AccountKind.Personal;

        var guess = OwnAccounts.Suggest(transactions, known).FirstOrDefault(guess => guess.Number == number)
            ?? OwnAccounts.Describe(transactions, known, number);
        return guess?.Kind;
    }
}
