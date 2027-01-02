namespace Pennywise.Core;

public enum ShopsAnswer { Unanswered, All, No }

public sealed record AccountPurpose(long AccountId, IReadOnlyList<long> LineIds, ShopsAnswer Shops = ShopsAnswer.Unanswered);

public static class AccountPurposes
{
    private const int MonthsToAsk = 3;

    public static bool CanHaveOne(Account account, long? billsAccount) =>
        account.Kind is not (AccountKind.Joint or AccountKind.Bills or AccountKind.CreditCard) && account.Id != billsAccount;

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
                && payment.Parts.Any(part => part.OtherAccountId == accountId && part.LineId is null && part.Event is null))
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
        IReadOnlyList<BudgetLine> lines, long? billsAccount, IReadOnlyList<Linked> linked,
        IReadOnlyList<ReturnedMoney>? returned = null)
    {
        var byId = payments.ToDictionary(payment => payment.Id);
        var changed = new Dictionary<long, Payment>();
        foreach (var purpose in purposes)
        {
            var account = accounts.FirstOrDefault(account => account.Id == purpose.AccountId);
            var chosen = lines.Where(line => purpose.LineIds.Contains(line.Id)).ToList();
            if (account is null || chosen.Count == 0 || !CanHaveOne(account, billsAccount))
                continue;

            var saving = chosen.Where(line => line.Kind == LineKind.Saving).Select(line => (long?)line.Id).ToHashSet();
            var unused = new Dictionary<long, decimal>();
            var counting = Counting(payments, accounts, account.Id);
            var (repaid, wentBack) = Repaid(returned ?? [], account.Id, counting.Select(payment => payment.Id).ToHashSet());
            var ownFrom = OwnFrom(payments, account.Id);
            var back = wentBack.Keys
                .Where(id => counting.All(payment => payment.Id != id) && !(byId[id].Transaction.Date >= ownFrom))
                .Select(id => byId[id]);
            foreach (var (transfer, counts) in counting.Select(payment => (payment, true))
                .Concat(back.Select(payment => (payment, false))))
            {
                var used = 0m;
                foreach (var id in linked.Where(link => link.TransferId == transfer.Id).Select(link => link.PaymentId).Distinct())
                {
                    var open = unused.TryGetValue(id, out var rest)
                        ? rest
                        : -byId[id].Parts.Where(part => saving.Contains(part.LineId)).Sum(part => part.Amount);
                    var taken = Math.Clamp(open, 0m, Math.Max(0m, transfer.Transaction.Amount - used));
                    unused[id] = open - taken;
                    used += taken;
                }

                var current = changed.GetValueOrDefault(transfer.Id, transfer);
                changed[transfer.Id] = current with
                {
                    Parts = current.Parts
                        .SelectMany(part => part.OtherAccountId == account.Id && part.LineId is null
                            ? Divided(part, chosen, transfer.Transaction.Date, used, counts,
                                repaid.GetValueOrDefault(transfer.Id), wentBack.GetValueOrDefault(transfer.Id))
                            : [part])
                        .ToList(),
                };
            }
        }

        return payments.Select(payment => changed.GetValueOrDefault(payment.Id, payment)).ToList();
    }

    private static (Dictionary<long, decimal> Repaid, Dictionary<long, decimal> WentBack) Repaid(
        IReadOnlyList<ReturnedMoney> returned, long accountId, HashSet<long> counting)
    {
        var repaid = new Dictionary<long, decimal>();
        var wentBack = new Dictionary<long, decimal>();
        foreach (var (transfer, amount, lent) in returned)
        {
            var row = transfer.MirrorId is { } mirror && counting.Contains(mirror) ? mirror : transfer.Row.Id;
            var into = lent ? transfer.From == accountId ? repaid : null
                : transfer.To == accountId ? repaid : transfer.From == accountId ? wentBack : null;
            if (into is not null)
                into[row] = into.GetValueOrDefault(row) + amount;
        }

        return (repaid, wentBack);
    }

    private static IEnumerable<PlacedPart> Divided(
        PlacedPart transfer, List<BudgetLine> chosen, DateOnly date, decimal used, bool counts, decimal repaid,
        decimal wentBack)
    {
        var sign = Math.Sign(transfer.Amount);
        var excluded = Math.Min(Math.Abs(transfer.Amount), repaid);
        var back = Math.Min(Math.Abs(transfer.Amount) - excluded, wentBack);
        var rest = transfer.Amount - sign * (excluded + back);
        var parts = new List<PlacedPart>();
        if (back > 0m)
            parts.AddRange(OnLines(transfer with { Amount = sign * back, WentBack = true }, chosen, date, 0m));
        if (rest != 0m)
            parts.AddRange(counts ? OnLines(transfer with { Amount = rest }, chosen, date, used) : [transfer with { Amount = rest }]);
        if (excluded > 0m)
            parts.Add(transfer with { Amount = sign * excluded });

        return parts;
    }

    private static IEnumerable<PlacedPart> OnLines(
        PlacedPart transfer, List<BudgetLine> chosen, DateOnly date, decimal used)
    {
        var amount = transfer.Amount - Math.Min(used, Math.Max(0m, transfer.Amount));
        if (amount == 0m)
            return [transfer];

        var running = chosen.Where(line => !(date >= line.StoppedFrom)).ToList();
        return Split.ByBudget(amount, running.Count > 0 ? running : chosen, date)
            .Select(share => transfer with { LineId = share.LineId, Amount = share.Amount });
    }
}
