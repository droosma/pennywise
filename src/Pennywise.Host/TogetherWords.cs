using Pennywise.Core;

namespace Pennywise.Host;

public sealed class TogetherWords(IReadOnlyList<Account> own, Naming naming)
{
    public static IReadOnlyList<StoredTransaction> Payments(Together together) =>
        together.Others.Prepend(together.Payment)
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();

    public string Who(StoredTransaction payment) =>
        OwnAccount(payment)?.Name ?? naming.Of(payment.Transaction).Title;

    public string Names(Together together) => Names(Payments(together));

    public string Sentence(Together together)
    {
        var payments = Payments(together);
        var paid = payments.Where(payment => payment.Transaction.Amount < 0).ToList();
        var came = payments.Where(payment => payment.Transaction.Amount > 0).ToList();
        var days = payments[^1].Transaction.Date.DayNumber - payments[0].Transaction.Date.DayNumber;
        var when = days switch { 0 => "on the same day", 1 => "1 day apart", _ => $"{days} days apart" };

        return together.With switch
        {
            PaidWith.PassedOn => $"{Side(came)}, passed on to {Side(paid)} {when}",
            PaidWith.PaidBack => $"{Side(paid)}, paid back by {together.Person ?? Names(came)} {Sum(came)} {when}",
            _ => $"{Side(paid)}, paid with money from {NameOf(together.AccountId)} {Sum(came)} {when}",
        };
    }

    public static IReadOnlyList<StoredTransaction> Payments(Moved moved) =>
        moved.Transfers.Select(transfer => transfer.Payment).Prepend(moved.Payment)
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();

    public string Accounts(Moved moved) =>
        string.Join(" and ", moved.Transfers.Select(transfer => NameOf(transfer.AccountId)).Distinct());

    public string OutsideAlways => "Not in the budget";

    public string Outside(Moved moved) =>
        $"{(moved.Payment.Transaction.Amount < 0 ? "Paid from" : "Moved to")} {Accounts(moved)}";

    public string Sentence(Moved moved) =>
        $"{Who(moved.Payment)} {Dutch.Euro(Math.Abs(moved.Payment.Transaction.Amount))}, " +
        $"{(moved.Payment.Transaction.Amount < 0 ? "paid with money from" : "moved to")} {Accounts(moved)}";

    public string? Difference(Together together)
    {
        var account = NameOf(together.Payment.AccountId);
        if (together.Difference > 0)
            return $"{Dutch.Euro(together.Difference)} stays with {account}";
        if (together.Difference < 0)
            return $"{Dutch.Euro(-together.Difference)} more came in on {account}";

        var amounts = Payments(together).Select(payment => payment.Transaction.Amount).ToList();
        return together.With == PaidWith.PaidBack && amounts.Sum() < 0
            ? $"A part of {Dutch.Euro(-amounts.Where(amount => amount < 0).Sum())} came back"
            : null;
    }

    private Account? OwnAccount(StoredTransaction payment)
    {
        var number = Account.Normalize(payment.Transaction.CounterAccount);
        return own.FirstOrDefault(account => Account.Normalize(account.Number) == number);
    }

    public string NameOf(long? id) => own.Single(account => account.Id == id).Name;

    private string Names(IReadOnlyList<StoredTransaction> payments) =>
        string.Join(" and ", payments.Select(Who).Distinct());

    private static string Sum(IReadOnlyList<StoredTransaction> payments) =>
        Dutch.Euro(Math.Abs(payments.Sum(payment => payment.Transaction.Amount)));

    private string Side(IReadOnlyList<StoredTransaction> payments) => $"{Names(payments)} {Sum(payments)}";
}
