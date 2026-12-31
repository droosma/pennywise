namespace Pennywise.Core;

public sealed record Movement(DateOnly Date, decimal Amount, long PaymentId = 0);

public sealed record AccountHistory(IReadOnlyList<Movement> Payments, IReadOnlyList<Period> Files, IReadOnlyList<Movement> Seen)
{
    public static AccountHistory Empty { get; } = new([], [], []);

    public static AccountHistory Of(
        Account account, IReadOnlyList<Account> accounts, IReadOnlyList<Payment> payments, IReadOnlyList<Period> files)
    {
        var number = Account.Normalize(account.Number);
        var others = accounts
            .Where(other => other.Id != account.Id)
            .Select(other => Account.Normalize(other.Number))
            .ToHashSet();
        decimal Sent(Payment payment)
        {
            var counter = Account.Normalize(payment.Transaction.CounterAccount);
            return counter == number ? payment.Transaction.Amount
                : others.Contains(counter) ? 0m
                : payment.Parts.Where(part => part.OtherAccountId == account.Id).Sum(part => part.Amount);
        }

        return new AccountHistory(
            payments
                .Where(payment => payment.AccountId == account.Id)
                .Select(payment => new Movement(payment.Transaction.Date, payment.Transaction.Amount, payment.Id))
                .ToList(),
            files,
            payments
                .Where(payment => payment.AccountId != account.Id)
                .Select(payment => new Movement(payment.Transaction.Date, -Sent(payment), payment.Id))
                .Where(movement => movement.Amount != 0m)
                .ToList());
    }
}

public enum StatementCover { Whole, Part, None }

public sealed record Coverage(StatementCover Cover, Period? Stated, IReadOnlyList<Period> Gaps, bool Short = false);

public sealed record CountedBalance(
    decimal Amount, Balance From, Coverage Coverage, IReadOnlyList<Movement> Payments, IReadOnlyList<Movement> Transfers)
{
    public static CountedBalance Typed(Balance balance) =>
        new(balance.Amount, balance, new Coverage(StatementCover.Whole, null, []), [], []);
}

public sealed record BalanceCheck(Balance Typed, decimal? Counted, bool Replaced)
{
    public decimal Unexplained => Counted is { } counted ? Typed.Amount - counted : 0m;
}

public static class BalanceCount
{
    public static CountedBalance? On(IReadOnlyList<Balance> typed, AccountHistory history, DateOnly date)
    {
        var effective = typed
            .GroupBy(balance => balance.Date)
            .Select(day => day.Last())
            .OrderBy(balance => balance.Date)
            .ToList();
        if (effective.Count == 0)
            return null;

        var from = effective.LastOrDefault(balance => balance.Date <= date) ?? effective[0];
        var forward = from.Date <= date;
        var (after, through) = forward ? (from.Date, date) : (date, from.Date);
        var (payments, transfers) = Between(history, after, through);
        var moved = payments.Sum(movement => movement.Amount) + transfers.Sum(movement => movement.Amount);

        return new CountedBalance(
            forward ? from.Amount + moved : from.Amount - moved, from, Cover(history, after, through), payments, transfers);
    }

    public static (IReadOnlyList<Movement> Payments, IReadOnlyList<Movement> Transfers) Between(
        AccountHistory history, DateOnly after, DateOnly through)
    {
        var stated = Stated(history.Files);
        var gaps = ImportGap.Among(null, history.Files);
        bool In(Movement movement) => movement.Date > after && movement.Date <= through;
        bool Covered(DateOnly date) => stated is not null && date >= stated.First && date <= stated.Last
            && !gaps.Any(gap => date > gap.First && date < gap.Last);

        return (history.Payments.Where(In).ToList(),
            history.Seen.Where(movement => In(movement) && !Covered(movement.Date)).ToList());
    }

    public static Coverage Cover(AccountHistory history, DateOnly after, DateOnly through)
    {
        var stated = Stated(history.Files);
        if (after >= through)
            return new Coverage(StatementCover.Whole, stated, []);
        if (stated is null)
            return new Coverage(StatementCover.None, null, []);

        var first = after.AddDays(1);
        var gaps = ImportGap.Among(null, history.Files)
            .Where(gap => gap.First < through && gap.Last > first)
            .ToList();
        var falls = stated.First.DayNumber - first.DayNumber > ImportGap.QuietDays
            || through.DayNumber - stated.Last.DayNumber > ImportGap.QuietDays;
        var whole = gaps.Count == 0 && !falls;
        var cover = whole ? StatementCover.Whole
            : stated.Last < first || stated.First > through ? StatementCover.None
            : StatementCover.Part;

        return new Coverage(cover, stated, gaps, falls);
    }

    public static IReadOnlyList<BalanceCheck> Checks(IReadOnlyList<Balance> typed, AccountHistory history)
    {
        var ordered = typed.OrderBy(balance => balance.Date).ToList();
        return ordered
            .Select((balance, index) =>
            {
                var replaced = index + 1 < ordered.Count && ordered[index + 1].Date == balance.Date;
                var counted = replaced
                    ? null
                    : On(ordered.Where(earlier => earlier.Date < balance.Date).ToList(), history, balance.Date)?.Amount;
                return new BalanceCheck(balance, counted, replaced);
            })
            .ToList();
    }

    private static Period? Stated(IReadOnlyList<Period> files) =>
        files.Count == 0 ? null : new Period(files.Min(file => file.First), files.Max(file => file.Last));
}

public sealed record AccountYear(
    Account Account, CountedBalance? Start, CountedBalance? End, Coverage Coverage,
    IReadOnlyList<Movement> Payments, IReadOnlyList<Movement> Transfers, IReadOnlyList<BalanceCheck> Checks, bool HasYear)
{
    public decimal? Difference => End?.Amount - Start?.Amount;
}

public sealed record Overview(int Year, DateOnly End, IReadOnlyList<int> Years, IReadOnlyList<AccountYear> Accounts)
{
    public IEnumerable<AccountYear> Known => Accounts.Where(account => account.HasYear);

    public IEnumerable<AccountYear> LeftOut => Accounts.Where(account => account.End is not null && !account.HasYear);

    public int Unknown => Accounts.Count(account => account.End is null);

    public decimal Start => Known.Sum(account => account.Start!.Amount);

    public decimal Now => Known.Sum(account => account.End!.Amount);

    public decimal Difference => Now - Start;

    public decimal NowLeftOut => LeftOut.Sum(account => account.End!.Amount);

    public static Overview Of(
        IReadOnlyList<Account> accounts, IReadOnlyList<Payment> payments,
        IReadOnlyDictionary<long, IReadOnlyList<Period>> files, IReadOnlyList<Balance> typed, int? year, DateOnly today)
    {
        var years = payments.Select(payment => payment.Transaction.Date.Year)
            .Concat(typed.Select(balance => balance.Date.AddDays(1).Year))
            .Append(today.Year)
            .Where(found => found <= today.Year)
            .Distinct()
            .Order()
            .ToList();
        var chosen = year is { } wanted && years.Contains(wanted) ? wanted : today.Year;
        var before = new DateOnly(chosen - 1, 12, 31);
        var end = chosen == today.Year ? today : new DateOnly(chosen, 12, 31);

        return new Overview(chosen, end, years, accounts.Select(account =>
        {
            var own = typed.Where(balance => balance.AccountId == account.Id).ToList();
            var history = AccountHistory.Of(account, accounts, payments, files.GetValueOrDefault(account.Id) ?? []);
            return YearOf(account, own, history, before, end, chosen == today.Year);
        }).ToList());
    }

    private static AccountYear YearOf(
        Account account, IReadOnlyList<Balance> own, AccountHistory history, DateOnly before, DateOnly end, bool running)
    {
        var first = BalanceCount.On(own, history, before);
        var last = BalanceCount.On(own, history, end);
        var opening = Near(own, before);
        var closing = running ? [] : Near(own, end);
        var typedBoth = opening.Count > 0 && (running ? last?.From.Date > before.AddDays(1) : closing.Count > 0);
        bool Known(DateOnly from, DateOnly newest)
        {
            var until = running && newest > before.AddDays(1) ? newest : Later(newest, end);
            return BalanceCount.Cover(history, Earlier(from, before), until).Cover == StatementCover.Whole;
        }
        var stated = first is not null && last is not null && Known(first.From.Date, last.From.Date);
        var later = own.Where(balance => balance.Date > before).ToList();
        var recent = BalanceCount.On(later, history, end);
        if (!stated && recent is not null && Known(before, recent.From.Date))
        {
            (first, last) = (BalanceCount.On(later, history, before), recent);
            stated = true;
        }

        if (typedBoth)
        {
            if (!stated || opening[0].Date > first!.From.Date)
                first = BalanceCount.On(opening, history, before);
            if (!running)
                last = BalanceCount.On(closing, history, end);
        }

        var after = Earlier(first?.From.Date ?? before, before);
        var through = Later(last?.From.Date ?? end, end);
        var (paid, moved) = BalanceCount.Between(history, after, through);
        return new AccountYear(
            account, first, last,
            BalanceCount.Cover(history, after, through), paid, moved,
            BalanceCount.Checks(own, history).Reverse().ToList(), stated || typedBoth);
    }

    private static IReadOnlyList<Balance> Near(IReadOnlyList<Balance> typed, DateOnly yearEnd)
    {
        return typed
            .Where(balance => balance.Date >= yearEnd.AddDays(-ImportGap.QuietDays) && balance.Date <= yearEnd.AddDays(1))
            .GroupBy(balance => balance.Date)
            .OrderByDescending(day => day.Key == yearEnd)
            .ThenByDescending(day => day.Key)
            .FirstOrDefault()?.ToList() ?? [];
    }

    private static DateOnly Earlier(DateOnly one, DateOnly other) => one < other ? one : other;

    private static DateOnly Later(DateOnly one, DateOnly other) => one > other ? one : other;
}
