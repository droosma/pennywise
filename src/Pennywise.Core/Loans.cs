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

public sealed record RepaymentGuess(MovedMoney Transfer, IReadOnlyList<Lent> Loans);

public sealed record EarlierLoan(Payment Payment, MovedMoney Transfer)
{
    public string Key => Core.Loans.PairKey(Payment.Id, Transfer.Row.Id);
}

public sealed record TransferLoanGuess(MovedMoney Transfer, IReadOnlyList<Payment> Costs, string Why);

public static partial class Loans
{
    private const int DaysMirrored = 3;
    private const int Standing = 3;
    private const int DaysEarlier = 365;
    private const int DaysBeforeTransfer = 14;
    private const int MostCosts = 4;
    private const decimal SmallestWithoutAWord = 50m;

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
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<BudgetLine> lines,
        LoanBook book, IReadOnlyList<RepaymentGuess> guessed, DateOnly today)
    {
        var transfers = Transfers(payments, accounts);
        var linked = Linked(book);
        var lenders = ProposedLenders(accounts);
        var standing = StandingTransfers(transfers);
        var taken = guessed.Select(guess => guess.Transfer.Row.Id).ToHashSet();
        var found = new List<EarlierLoan>();
        foreach (var payment in Unplanned(payments, transfers, book, today)
            .Where(payment => lenders.Contains(payment.AccountId))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id))
        {
            var date = payment.Transaction.Date;
            var transfer = transfers.FirstOrDefault(one => one.To == payment.AccountId
                && one.Amount == -payment.Transaction.Amount
                && one.Date >= date && one.Date <= today && one.Date.DayNumber - date.DayNumber <= DaysEarlier
                && !standing.Contains(one) && !linked.Any(one.Is) && !taken.Contains(one.Row.Id)
                && !NamesALine(one.Row.Transaction, lines)
                && !book.Declined.Contains(TransferKey(one.Row.Id))
                && !book.Declined.Contains(PairKey(payment.Id, one.Row.Id))
                && (HasAdvanceWord(payment.Transaction) || HasAdvanceWord(one.Row.Transaction)
                    || (one.Amount >= SmallestWithoutAWord && SameWord(payment.Transaction, one.Row.Transaction))));
            if (transfer is null)
                continue;

            taken.Add(transfer.Row.Id);
            found.Add(new EarlierLoan(payment, transfer));
        }

        return found;
    }

    public static IReadOnlyList<TransferLoanGuess> FromTransfers(
        IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<BudgetLine> lines,
        LoanBook book, DateOnly today)
    {
        var transfers = Transfers(payments, accounts);
        var standing = StandingTransfers(transfers);
        var linked = Linked(book);
        var lenders = ProposedLenders(accounts);
        var cards = accounts.Where(account => account.Kind == AccountKind.CreditCard).Select(account => account.Id).ToHashSet();
        var byId = payments.ToDictionary(payment => payment.Id);
        var costs = Unplanned(payments, transfers, book, today)
            .OrderByDescending(payment => payment.Transaction.Date)
            .ThenByDescending(payment => payment.Id)
            .ToList();
        var taken = new HashSet<long>();
        var found = new List<TransferLoanGuess>();
        foreach (var transfer in transfers)
        {
            var row = transfer.Row.Transaction;
            if (!lenders.Contains(transfer.From) || transfer.Date > today || standing.Contains(transfer)
                || linked.Any(transfer.Is) || byId[transfer.Row.Id].Parts.Any(part => part.SettlementId is not null)
                || NamesALine(row, lines) || book.Declined.Contains(LentKey(transfer.Row.Id)))
                continue;

            var advance = HasAdvanceWord(row);
            var near = costs
                .Where(cost => cost.AccountId != transfer.From && !taken.Contains(cost.Id)
                    && -cost.Transaction.Amount <= transfer.Amount && cost.Transaction.Date <= transfer.Date
                    && transfer.Date.DayNumber - cost.Transaction.Date.DayNumber <= DaysBeforeTransfer)
                .ToList();
            var together = Together(near, row, transfer.Amount, advance, cards);
            if (together is null || (transfer.Amount < SmallestWithoutAWord && !advance
                && !together.Any(cost => HasAdvanceWord(cost.Transaction))))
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

    private static HashSet<long> ProposedLenders(IReadOnlyList<Account> accounts) => accounts
        .Where(account => account.Kind is AccountKind.Pot or AccountKind.Bills)
        .Select(account => account.Id)
        .ToHashSet();

    private static IEnumerable<Payment> Unplanned(
        IReadOnlyList<Payment> payments, IReadOnlyList<MovedMoney> transfers, LoanBook book, DateOnly today)
    {
        var moved = transfers.SelectMany(one => new[] { one.Row.Id, one.MirrorId ?? one.Row.Id }).ToHashSet();
        var borrowed = book.Links.Where(link => link.Role == LoanRole.Cost).Select(link => link.TransactionId).ToHashSet();
        var budgeted = payments
            .Where(payment => payment.Transaction.Amount < 0 && payment.Parts.Any(part => part.LineId is not null))
            .GroupBy(AccountShops.Key)
            .ToDictionary(shop => shop.Key, shop => shop.Min(payment => payment.Transaction.Date));
        return payments.Where(payment => IsCost(payment, today)
            && !moved.Contains(payment.Id) && !borrowed.Contains(payment.Id)
            && payment.Parts.All(part => part.LineId is null && part.SettlementId is null)
            && !(budgeted.TryGetValue(AccountShops.Key(payment), out var since) && since <= payment.Transaction.Date));
    }

    private static bool NamesALine(BankTransaction transfer, IReadOnlyList<BudgetLine> lines) =>
        lines.Any(line => Regex.IsMatch(transfer.Description, $@"(?<!\w){Regex.Escape(line.Name)}(?!\w)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static IReadOnlyList<Payment>? Together(
        List<Payment> near, BankTransaction transfer, decimal amount, bool advance, HashSet<long> cards)
    {
        List<Payment>[][] tiers =
        [
            near.GroupBy(AccountShops.Key).Select(shop => shop.ToList()).ToArray(),
            [near.Where(cost => cards.Contains(cost.AccountId)).ToList()],
            [near],
        ];
        return tiers
            .Select(tier => tier.Select(costs => WithSameWord(costs, transfer, amount)).FirstOrDefault(set => set is not null)
                ?? tier.Select(costs => Fitting(advance ? costs : costs.Where(cost => cards.Contains(cost.AccountId)).ToList(), amount))
                    .FirstOrDefault(set => set is not null))
            .FirstOrDefault(set => set is not null);
    }

    private static IReadOnlyList<Payment>? WithSameWord(List<Payment> from, BankTransaction transfer, decimal amount)
    {
        var named = from.Where(cost => SameWord(cost.Transaction, transfer)).ToList();
        if (named.Count == 0)
            return null;

        var byAmount = ByAmount(from);
        return Enumerable.Range(0, MostCosts)
            .SelectMany(others => named.SelectMany(cost =>
                Sets(from, byAmount, others, amount + cost.Transaction.Amount)
                    .Where(set => !set.Contains(cost))
                    .Select(set => (IReadOnlyList<Payment>)[cost, .. set])))
            .FirstOrDefault();
    }

    private static IReadOnlyList<Payment>? Fitting(List<Payment> from, decimal amount)
    {
        var byAmount = ByAmount(from);
        return Enumerable.Range(1, MostCosts).SelectMany(size => Sets(from, byAmount, size, amount)).FirstOrDefault();
    }

    private static ILookup<decimal, int> ByAmount(List<Payment> from) =>
        Enumerable.Range(0, from.Count).ToLookup(index => -from[index].Transaction.Amount);

    private static IEnumerable<IReadOnlyList<Payment>> Sets(
        List<Payment> from, ILookup<decimal, int> byAmount, int size, decimal amount, int start = 0)
    {
        if (size == 0)
        {
            if (amount == 0m)
                yield return [];
            yield break;
        }

        if (size == 1)
        {
            foreach (var index in byAmount[amount].Where(index => index >= start))
                yield return [from[index]];
            yield break;
        }

        for (var index = start; index <= from.Count - size; index++)
        {
            var left = amount + from[index].Transaction.Amount;
            if (left <= 0m)
                continue;

            foreach (var rest in Sets(from, byAmount, size - 1, left, index + 1))
                yield return [from[index], .. rest];
        }
    }

    private static bool IsCost(Payment payment, DateOnly today) =>
        payment.Transaction.Amount < 0 && payment.Transaction.Date <= today && !StillATransfer(payment);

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
