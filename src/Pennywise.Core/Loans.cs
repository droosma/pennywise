using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record Loan(
    long Id, long AccountId, long? ComesBackFrom = null, string? Name = null, DateOnly? AskedOn = null,
    DateOnly? StaysCostOn = null);

public static class LoanRole
{
    public const string Cost = "cost";
    public const string Borrowed = "borrowed";
    public const string PutBack = "put_back";
}

public sealed record LoanLink(long LoanId, long TransactionId, string Role, decimal Amount);

public sealed record LoanBook(IReadOnlyList<Loan> Loans, IReadOnlyList<LoanLink> Links, IReadOnlySet<string> Declined)
{
    public static LoanBook Empty { get; } = new([], [], new HashSet<string>());

    public long? LoanOf(long costId) =>
        Links.FirstOrDefault(link => link.TransactionId == costId && link.Role == LoanRole.Cost)?.LoanId;
}

public sealed record MovedMoney(Payment Row, long From, long To, long? MirrorId)
{
    public decimal Amount => Math.Abs(Row.Transaction.Amount);

    public DateOnly Date => Row.Transaction.Date;

    public bool Is(long id) => Row.Id == id || MirrorId == id;
}

public sealed record CameBack(MovedMoney Transfer, decimal Amount);

public sealed record Lent(
    Loan Loan, IReadOnlyList<Payment> Costs, MovedMoney? Borrowed, decimal Amount, DateOnly Since,
    IReadOnlyList<CameBack> Back)
{
    private const int MonthsBeforeAsking = 2;
    private const int MonthsBeforeAskingAgain = 3;

    public long Id => Loan.Id;

    public decimal Returned => Back.Sum(one => one.Amount);

    public decimal Rest => Math.Max(0m, Amount - Returned);

    public decimal Open => Loan.StaysCostOn is null ? Rest : 0m;

    public long Lender => Loan.AccountId;

    public bool Asks(DateOnly today) => Open > 0m
        && (Loan.AskedOn is { } asked ? asked.AddMonths(MonthsBeforeAskingAgain) : Since.AddMonths(MonthsBeforeAsking)) <= today;
}

public sealed record RepaymentGuess(MovedMoney Transfer, IReadOnlyList<Lent> Loans)
{
    public string Key => Core.Loans.TransferKey(Transfer.Row.Id);
}

public sealed record EarlierLoan(Payment Payment, MovedMoney Transfer)
{
    public string Key => Core.Loans.PairKey(Payment.Id, Transfer.Row.Id);
}

public sealed record TransferLoanGuess(MovedMoney Transfer, IReadOnlyList<Payment> Costs, string Why)
{
    public string Key => Core.Loans.LentKey(Transfer.Row.Id);
}

public static partial class Loans
{
    private const int DaysMirrored = 3;
    private const int Standing = 3;
    private const int DaysEarlier = 365;
    private const int DaysBeforeTransfer = 14;
    private const int MostCosts = 4;
    private const int MostCandidates = 20;

    public static string TransferKey(long transferId) => $"back:{transferId}";

    public static string PairKey(long paymentId, long transferId) => $"old:{paymentId}:{transferId}";

    public static string LentKey(long transferId) => $"lent:{transferId}";

    public static bool CanBorrowFrom(Account account) => account.Kind is not (AccountKind.Joint or AccountKind.CreditCard);

    public static bool HasAdvanceWord(BankTransaction row) => AdvanceWords().IsMatch($"{row.Description} {row.CounterName}");

    public static IReadOnlyList<MovedMoney> Transfers(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts)
    {
        var numbers = accounts.ToDictionary(account => Account.Normalize(account.Number), account => account.Id);
        var moved = payments
            .Where(StillATransfer)
            .Select(payment => (Payment: payment,
                Other: numbers.TryGetValue(Account.Normalize(payment.Transaction.CounterAccount), out var id)
                    && id != payment.AccountId ? id : (long?)null))
            .Where(one => one.Other is not null && one.Payment.Transaction.Amount != 0m)
            .OrderBy(one => one.Payment.Transaction.Date)
            .ThenBy(one => one.Payment.Id)
            .ToList();
        var outgoing = moved.Where(one => one.Payment.Transaction.Amount < 0).ToList();
        var found = new List<MovedMoney>();
        foreach (var (row, from) in moved.Where(one => one.Payment.Transaction.Amount > 0))
        {
            var mirror = outgoing.FindIndex(one => one.Payment.AccountId == from && one.Other == row.AccountId
                && one.Payment.Transaction.Amount == -row.Transaction.Amount
                && Math.Abs(one.Payment.Transaction.Date.DayNumber - row.Transaction.Date.DayNumber) <= DaysMirrored);
            long? mirrorId = null;
            if (mirror >= 0)
            {
                mirrorId = outgoing[mirror].Payment.Id;
                outgoing.RemoveAt(mirror);
            }

            found.Add(new MovedMoney(row, from!.Value, row.AccountId, mirrorId));
        }

        found.AddRange(outgoing.Select(one => new MovedMoney(one.Payment, one.Payment.AccountId, one.Other!.Value, null)));
        return found.OrderBy(one => one.Date).ThenBy(one => one.Row.Id).ToList();
    }

    public static IReadOnlyList<Lent> Of(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, LoanBook book, DateOnly today)
    {
        if (book.Loans.Count == 0)
            return [];

        var byId = payments.ToDictionary(payment => payment.Id);
        var transfers = Transfers(payments, accounts);
        var links = book.Links.ToLookup(link => link.LoanId);
        var found = new List<Lent>();
        foreach (var loan in book.Loans)
        {
            var costs = links[loan.Id]
                .Where(link => link.Role == LoanRole.Cost && byId.ContainsKey(link.TransactionId))
                .Select(link => (Payment: byId[link.TransactionId], link.Amount))
                .Where(cost => IsCost(cost.Payment, today))
                .OrderBy(cost => cost.Payment.Transaction.Date)
                .ThenBy(cost => cost.Payment.Id)
                .ToList();
            MovedMoney? borrowed = null;
            decimal amount;
            DateOnly since;
            if (links[loan.Id].FirstOrDefault(link => link.Role == LoanRole.Borrowed) is { } lent)
            {
                borrowed = transfers.FirstOrDefault(one =>
                    one.Is(lent.TransactionId) && one.From == loan.AccountId && one.Date <= today);
                if (borrowed is null)
                    continue;

                (amount, since) = (lent.Amount, borrowed.Date);
            }
            else if (costs.Count > 0)
                (amount, since) = (costs.Sum(cost => cost.Amount), costs[0].Payment.Transaction.Date);
            else
                continue;

            var back = links[loan.Id]
                .Where(link => link.Role == LoanRole.PutBack)
                .Select(link => (link.Amount, Transfer: transfers.FirstOrDefault(one => one.Is(link.TransactionId))))
                .Where(one => one.Transfer is not null && one.Transfer.Date <= today && one.Transfer.To == loan.AccountId)
                .Select(one => new CameBack(one.Transfer!, one.Amount))
                .OrderBy(one => one.Transfer.Date)
                .ThenBy(one => one.Transfer.Row.Id)
                .ToList();
            found.Add(new Lent(loan, costs.Select(cost => cost.Payment).ToList(), borrowed, amount, since, back));
        }

        return found.OrderBy(lent => lent.Since).ThenBy(lent => lent.Id).ToList();
    }

    public static IReadOnlyList<(long LoanId, decimal Amount)> Share(
        decimal amount, IReadOnlyList<Lent> loans, long? first = null)
    {
        var shares = new List<(long, decimal)>();
        foreach (var lent in loans.OrderByDescending(lent => lent.Id == first))
        {
            var share = Math.Min(amount, lent.Open);
            if (share <= 0m)
                continue;

            shares.Add((lent.Id, share));
            amount -= share;
        }

        return shares;
    }

    public static IReadOnlyList<RepaymentGuess> Suggest(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<Lent> lent, LoanBook book,
        DateOnly today)
    {
        var transfers = Transfers(payments, accounts);
        var linked = Linked(book);
        var standing = StandingTransfers(transfers);
        var open = lent.ToDictionary(one => one.Id, one => one.Open);
        var found = new List<RepaymentGuess>();
        foreach (var transfer in transfers)
        {
            if (transfer.Date > today || linked.Any(transfer.Is)
                || book.Declined.Contains(TransferKey(transfer.Row.Id)))
                continue;

            var candidates = lent
                .Where(one => one.Lender == transfer.To && one.Since <= transfer.Date && open[one.Id] > 0m)
                .OrderByDescending(one => Fits(one, transfer))
                .ThenBy(one => one.Since)
                .ThenBy(one => one.Id)
                .ToList();
            if (candidates.Count == 0 || transfer.Amount > candidates.Sum(one => open[one.Id])
                || (standing.Contains(transfer) && !Fits(candidates[0], transfer)))
                continue;

            found.Add(new RepaymentGuess(transfer, candidates));
            var left = transfer.Amount;
            foreach (var one in candidates)
            {
                var share = Math.Min(left, open[one.Id]);
                open[one.Id] -= share;
                left -= share;
            }
        }

        return found
            .OrderByDescending(guess => Fits(guess.Loans[0], guess.Transfer))
            .ThenBy(guess => guess.Transfer.Date)
            .ThenBy(guess => guess.Transfer.Row.Id)
            .ToList();
    }

    public static IReadOnlyList<EarlierLoan> Earlier(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<AccountPurpose> purposes,
        LoanBook book, IReadOnlyList<RepaymentGuess> guessed, DateOnly today)
    {
        var transfers = Transfers(payments, accounts);
        var linked = Linked(book);
        var lenders = accounts.Where(CanBorrowFrom).Select(account => account.Id).ToHashSet();
        var borrowed = book.Links.Where(link => link.Role == LoanRole.Cost).Select(link => link.TransactionId).ToHashSet();
        var standing = StandingTransfers(transfers);
        var taken = guessed.Select(guess => guess.Transfer.Row.Id).ToHashSet();
        var bought = payments
            .Where(payment => lenders.Contains(payment.AccountId) && !borrowed.Contains(payment.Id)
                && payment.Transaction.Amount < 0 && payment.Parts.Any(part => part.LineId is not null))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id);
        var found = new List<EarlierLoan>();
        foreach (var payment in bought)
        {
            var date = payment.Transaction.Date;
            var own = purposes
                .Where(purpose => payment.Parts.Any(part => part.LineId is { } line && purpose.LineIds.Contains(line)))
                .Select(purpose => purpose.AccountId)
                .ToHashSet();
            var transfer = transfers.FirstOrDefault(one => one.To == payment.AccountId
                && one.Amount == -payment.Transaction.Amount
                && one.Date >= date && one.Date <= today && one.Date.DayNumber - date.DayNumber <= DaysEarlier
                && !linked.Any(one.Is) && !taken.Contains(one.Row.Id)
                && !book.Declined.Contains(TransferKey(one.Row.Id))
                && !book.Declined.Contains(PairKey(payment.Id, one.Row.Id))
                && (SameWord(payment.Transaction, one.Row.Transaction)
                    || (!standing.Contains(one) && (own.Contains(one.From) || HasAdvanceWord(payment.Transaction)))));
            if (transfer is null)
                continue;

            taken.Add(transfer.Row.Id);
            found.Add(new EarlierLoan(payment, transfer));
        }

        return found;
    }

    public static IReadOnlyList<TransferLoanGuess> FromTransfers(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, LoanBook book, DateOnly today)
    {
        var transfers = Transfers(payments, accounts);
        var standing = StandingTransfers(transfers);
        var linked = Linked(book);
        var lenders = accounts.Where(CanBorrowFrom).Select(account => account.Id).ToHashSet();
        var cards = accounts.Where(account => account.Kind == AccountKind.CreditCard).Select(account => account.Id).ToHashSet();
        var taken = book.Links.Where(link => link.Role == LoanRole.Cost).Select(link => link.TransactionId).ToHashSet();
        var byId = payments.ToDictionary(payment => payment.Id);
        var costs = payments
            .Where(payment => IsCost(payment, today) && payment.Parts.All(part => part.SettlementId is null))
            .OrderByDescending(payment => payment.Transaction.Date)
            .ThenByDescending(payment => payment.Id)
            .ToList();
        var found = new List<TransferLoanGuess>();
        foreach (var transfer in transfers)
        {
            if (!lenders.Contains(transfer.From) || transfer.Date > today || standing.Contains(transfer)
                || linked.Any(transfer.Is) || byId[transfer.Row.Id].Parts.Any(part => part.SettlementId is not null)
                || book.Declined.Contains(LentKey(transfer.Row.Id)))
                continue;

            var near = costs
                .Where(cost => cost.AccountId != transfer.From && !taken.Contains(cost.Id)
                    && -cost.Transaction.Amount <= transfer.Amount && cost.Transaction.Date <= transfer.Date
                    && transfer.Date.DayNumber - cost.Transaction.Date.DayNumber <= DaysBeforeTransfer)
                .Take(MostCandidates)
                .ToList();
            var advance = HasAdvanceWord(transfer.Row.Transaction);
            var together = Enumerable.Range(1, MostCosts)
                .SelectMany(size => Sets(near, size, transfer.Amount))
                .Where(set => advance || set.All(cost => cards.Contains(cost.AccountId))
                    || set.Any(cost => SameWord(cost.Transaction, transfer.Row.Transaction)))
                .OrderByDescending(set => set.Any(cost => SameWord(cost.Transaction, transfer.Row.Transaction)))
                .FirstOrDefault();
            if (together is null)
                continue;

            taken.UnionWith(together.Select(cost => cost.Id));
            var why = together.Count == 1
                ? "a cost of the same amount in the 14 days before"
                : $"{together.Count} costs of the 14 days before are the amount together";
            found.Add(new TransferLoanGuess(transfer, together.OrderBy(cost => cost.Transaction.Date).ThenBy(cost => cost.Id).ToList(), why));
        }

        return found;
    }

    public static IReadOnlyList<MovedMoney> Lendable(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, LoanBook book, DateOnly today)
    {
        var transfers = Transfers(payments, accounts);
        var standing = StandingTransfers(transfers);
        var linked = Linked(book, LoanRole.Borrowed);
        var lenders = accounts.Where(CanBorrowFrom).Select(account => account.Id).ToHashSet();
        return transfers
            .Where(one => lenders.Contains(one.From) && one.Date <= today && today.DayNumber - one.Date.DayNumber <= DaysEarlier
                && !standing.Contains(one) && !linked.Any(one.Is))
            .OrderByDescending(one => one.Date)
            .ThenByDescending(one => one.Row.Id)
            .ToList();
    }

    public static IReadOnlyList<ReturnedMoney> Returned(IReadOnlyList<Lent> lent) =>
        lent.SelectMany(one => one.Back)
            .GroupBy(one => one.Transfer.Row.Id)
            .Select(one => new ReturnedMoney(one.First().Transfer, one.Sum(back => back.Amount)))
            .Concat(lent.Where(one => one.Borrowed is not null)
                .Select(one => new ReturnedMoney(one.Borrowed!, one.Amount, Lent: true)))
            .ToList();

    private static IEnumerable<IReadOnlyList<Payment>> Sets(IReadOnlyList<Payment> from, int size, decimal amount, int start = 0)
    {
        if (size == 0)
        {
            if (amount == 0m)
                yield return [];
            yield break;
        }

        for (var index = start; index <= from.Count - size; index++)
        {
            var left = amount + from[index].Transaction.Amount;
            if (left < 0m)
                continue;

            foreach (var rest in Sets(from, size - 1, left, index + 1))
                yield return [from[index], .. rest];
        }
    }

    private static bool IsCost(Payment payment, DateOnly today) =>
        payment.Transaction.Amount < 0 && payment.Transaction.Date <= today && payment.Parts.Count > 0
        && !StillATransfer(payment);

    private static HashSet<long> Linked(LoanBook book, string? role = null) => book.Links
        .Where(link => link.Role != LoanRole.Cost && (role is null || link.Role == role))
        .Select(link => link.TransactionId)
        .ToHashSet();

    private static bool Fits(Lent lent, MovedMoney transfer) =>
        lent.Loan.ComesBackFrom == transfer.From
        || lent.Costs.Any(cost => SameWord(cost.Transaction, transfer.Row.Transaction))
        || (lent.Loan.Name is { } name && transfer.Row.Transaction.Description.Contains(name, StringComparison.OrdinalIgnoreCase));

    private static HashSet<MovedMoney> StandingTransfers(IReadOnlyList<MovedMoney> transfers) =>
        transfers
            .GroupBy(one => (one.From, one.To, one.Amount))
            .Where(same => same.Count() >= Standing)
            .SelectMany(same => same)
            .ToHashSet();

    private static bool SameWord(BankTransaction payment, BankTransaction transfer)
    {
        var bought = WordsOf(payment).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return WordsOf(transfer).Any(bought.Contains);

        static IEnumerable<string> WordsOf(BankTransaction row) => Word().Matches(row.Description)
            .Select(match => match.Value)
            .Where(word => !CommonWords().IsMatch(word));
    }

    private static bool StillATransfer(Payment payment) =>
        payment.Parts.Count > 0 && payment.Parts.All(part => part is { OtherAccountId: not null, LineId: null });

    [GeneratedRegex(@"\b(voorschot|voorschieten|voorgeschoten|voorgeschot|lenen|leen|geleend|lening|advance|advanced|borrow|borrowed|loan|lent)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex AdvanceWords();

    [GeneratedRegex(@"\p{L}{4,}")]
    private static partial Regex Word();

    [GeneratedRegex(@"^(card|payment|pinbetaling|betaling|overboeking|transfer|incasso|from|with|voor|naar|sparen|savings|account|rekening|monthly|maand)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex CommonWords();
}

public sealed record ReturnedMoney(MovedMoney Transfer, decimal Amount, bool Lent = false);
