namespace Pennywise.Core;

public enum ShopsAnswer { Unanswered, All, No }

public sealed record AccountPurpose(long AccountId, IReadOnlyList<long> LineIds, ShopsAnswer Shops = ShopsAnswer.Unanswered);

public static class AccountPurposes
{
    private const int MonthsToAsk = 3;

    public static bool CanHaveOne(Account account, long? billsAccount) =>
        account.Kind is not (AccountKind.Joint or AccountKind.Bills) && account.Id != billsAccount;

    public static IReadOnlyList<AccountPurpose> Active(
        IReadOnlyList<AccountPurpose> purposes, IReadOnlyList<Account> accounts, long? billsAccount) =>
        purposes
            .Where(purpose => accounts.Any(account => account.Id == purpose.AccountId && CanHaveOne(account, billsAccount)))
            .ToList();

    public static IReadOnlyList<Account> ToAsk(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<AccountPurpose> purposes, long? billsAccount) =>
        accounts
            .Where(account => account.Kind == AccountKind.Pot && CanHaveOne(account, billsAccount)
                && purposes.All(purpose => purpose.AccountId != account.Id)
                && Transfers(payments, accounts, account.Id)
                    .Where(payment => payment.Transaction.Amount < 0)
                    .Select(payment => (payment.Transaction.Date.Year, payment.Transaction.Date.Month))
                    .Distinct()
                    .Count() >= MonthsToAsk)
            .ToList();

    public static IReadOnlyList<Payment> Transfers(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, long accountId)
    {
        var joint = accounts.Where(account => account.Kind == AccountKind.Joint).Select(account => account.Id).ToHashSet();
        return payments
            .Where(payment => joint.Contains(payment.AccountId)
                && payment.Parts.Any(part => part.OtherAccountId == accountId && part.LineId is null))
            .ToList();
    }

    public static DateOnly? OwnFrom(IReadOnlyList<Payment> payments, long accountId) =>
        payments.Where(payment => payment.AccountId == accountId).Min(payment => (DateOnly?)payment.Transaction.Date);

    public static IReadOnlyList<Payment> Counting(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, long accountId)
    {
        var ownFrom = OwnFrom(payments, accountId);
        return Transfers(payments, accounts, accountId)
            .Where(payment => !(payment.Transaction.Date >= ownFrom))
            .ToList();
    }

    public static IReadOnlyList<Payment> Open(IReadOnlyList<Payment> payments, long accountId) =>
        payments.Where(payment => payment.AccountId == accountId && payment.Parts.Count == 0).ToList();

    public static IReadOnlySet<long> Held(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<AccountPurpose> purposes,
        long? billsAccount) =>
        Active(purposes, accounts, billsAccount)
            .Where(purpose => purpose.LineIds.Count > 0 && purpose.Shops == ShopsAnswer.Unanswered)
            .SelectMany(purpose => Open(payments, purpose.AccountId))
            .Select(payment => payment.Id)
            .ToHashSet();

    public static IReadOnlyList<Payment> Counted(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<AccountPurpose> purposes,
        IReadOnlyList<BudgetLine> lines, long? billsAccount, IReadOnlyList<Linked> linked)
    {
        var byId = payments.ToDictionary(payment => payment.Id);
        var changed = new Dictionary<long, Payment>();
        foreach (var purpose in purposes)
        {
            var account = accounts.FirstOrDefault(account => account.Id == purpose.AccountId);
            var chosen = lines.Where(line => purpose.LineIds.Contains(line.Id)).ToList();
            if (account is null || chosen.Count == 0 || !CanHaveOne(account, billsAccount))
                continue;

            foreach (var transfer in Counting(payments, accounts, account.Id))
            {
                var paidFor = linked
                    .Where(link => link.TransferId == transfer.Id)
                    .SelectMany(link => byId[link.PaymentId].Parts)
                    .Select(part => part.LineId)
                    .ToHashSet();
                var current = changed.GetValueOrDefault(transfer.Id, transfer);
                changed[transfer.Id] = current with
                {
                    Parts = current.Parts
                        .SelectMany(part => part.OtherAccountId == account.Id && part.LineId is null
                            ? OnLines(part, chosen, transfer.Transaction.Date, paidFor)
                            : [part])
                        .ToList(),
                };
            }
        }

        return payments.Select(payment => changed.GetValueOrDefault(payment.Id, payment)).ToList();
    }

    private static IEnumerable<PlacedPart> OnLines(
        PlacedPart transfer, List<BudgetLine> chosen, DateOnly date, HashSet<long?> paidFor)
    {
        var running = chosen.Where(line => !(date >= line.StoppedFrom)).ToList();
        var shares = Split.ByBudget(transfer.Amount, running.Count > 0 ? running : chosen, date);
        var used = chosen.Where(line => line.Kind == LineKind.Saving && paidFor.Contains(line.Id))
            .Select(line => line.Id)
            .ToHashSet();
        var counted = shares
            .Where(share => !(share.Amount > 0 && used.Contains(share.LineId)))
            .Select(share => transfer with { LineId = share.LineId, Amount = share.Amount })
            .ToList();
        return counted.Count > 0 ? counted : [transfer];
    }
}
