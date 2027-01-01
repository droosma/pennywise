namespace Pennywise.Core;

public sealed record AccountState(Account Account, IReadOnlyList<Balance> Typed, AccountHistory History);

public sealed record StaysSet(DateOnly Date, decimal Amount);

public sealed record MoveInput(
    IReadOnlyList<AccountState> Joint, AccountState Savings, IReadOnlyList<StaysSet> Stays,
    IReadOnlyList<BudgetLine> Lines, IReadOnlyList<Payment> Payments, IReadOnlyList<Linked> Linked,
    IReadOnlyDictionary<long, int> DueMonths, HouseholdMonths? Months = null)
{
    public HouseholdMonths Household => Months ?? HouseholdMonths.Calendar;
}

public sealed record MoveBill(long LineId, string Name, DateOnly Date, decimal Amount);

public abstract record Move(Account Savings)
{
    public sealed record NeedsBalance(Account Savings, Account Account, DateOnly? KnownTo) : Move(Savings);

    public sealed record Answer(
        Account Savings, long JointId, decimal Balance, DateOnly BalanceDate, decimal Stays, DateOnly NextDeposit,
        IReadOnlyList<MoveBill> ToCome, IReadOnlyList<MoveBill> ComeBack, decimal BackNotThere,
        IReadOnlyList<MoveBill> Kept) : Move(Savings)
    {
        private decimal Free => Balance - Stays - ToCome.Sum(bill => bill.Amount);

        private decimal Spare => Free - Kept.Sum(bill => bill.Amount);

        public decimal CanGo => Moves.Tens(Spare);

        public decimal Missing => Math.Max(0m, -Free);

        public decimal MayComeBack => ComeBack.Sum(bill => bill.Amount) - BackNotThere;

        public decimal Net => CanGo - MayComeBack;

        public decimal RoundedOff => Math.Max(0m, Spare) - CanGo;
    }
}

public static class Moves
{
    public const decimal DefaultStays = 250m;

    private const int FreshDays = 7;
    private const int ListedDays = 60;
    private const int MatchedDays = 120;
    private const int AheadDays = 14;
    private const int LateDays = 15;
    private const int DepositEarlyDays = 10;
    private const int MonthsLookedAt = 6;

    internal static decimal Tens(decimal amount) => Math.Floor(Math.Max(0m, amount) / 10) * 10;

    public static Move? For(MoveInput input, DateOnly today)
    {
        var savings = input.Savings.Account;
        if (input.Joint.Count == 0 || input.Joint.Any(joint => joint.Account.Id == savings.Id))
        {
            return null;
        }

        var balance = 0m;
        var known = today;
        var oldest = input.Joint[0].Account;
        foreach (var joint in input.Joint)
        {
            var (amount, to) = Known(joint, input.Payments, today);
            if (amount is not { } counted)
            {
                return new Move.NeedsBalance(savings, joint.Account, to);
            }

            balance += counted;
            if (to < known)
            {
                (known, oldest) = (to.Value, joint.Account);
            }
        }

        if (DepositAwaited(input.Payments, known, today, input.Household))
        {
            return new Move.NeedsBalance(savings, oldest, known);
        }

        var next = NextDeposit(input.Payments, today, input.Household);
        var stays = input.Stays.LastOrDefault()?.Amount ?? DefaultStays;
        var toCome = ToCome(input, today, next);
        var (comeBack, kept) = ComeBack(input, today);
        var back = comeBack.Sum(bill => bill.Amount);
        var notThere = 0m;
        if (comeBack.Count > 0)
        {
            var (saved, to) = Known(input.Savings, input.Payments, today);
            if (saved is not { } held)
            {
                return new Move.NeedsBalance(savings, savings, to);
            }

            notThere = Math.Max(0m, back - Math.Max(0m, held));
        }

        return new Move.Answer(
            savings, input.Joint[0].Account.Id, balance, known, stays, next, toCome, comeBack, notThere, kept);
    }

    private static (decimal? Amount, DateOnly? KnownTo) Known(
        AccountState state, IReadOnlyList<Payment> payments, DateOnly today)
    {
        var counted = BalanceCount.On(state.Typed, state.History, today);
        if (counted is null || counted.From.Date > today)
        {
            return (null, null);
        }

        var to = KnownTo(counted, state.History, today);
        var newest = payments
            .Where(payment => payment.AccountId == state.Account.Id && payment.Transaction.Date <= today)
            .Select(payment => payment.Transaction.Date)
            .DefaultIfEmpty(DateOnly.MinValue)
            .Max();
        var old = today.DayNumber - to.DayNumber > FreshDays || to < newest;
        return (old ? null : counted.Amount, to);
    }

    public static DateOnly NextDeposit(IReadOnlyList<Payment> payments, DateOnly today, HouseholdMonths? months = null)
    {
        if (months is { IsCalendar: false })
        {
            return NextStart(payments, today, months);
        }

        var deposits = Deposits(payments, today);
        var month = FirstOf(today);
        if (deposits.Count == 0)
        {
            return month.AddMonths(1);
        }

        var day = deposits.GroupBy(date => date.Day)
            .OrderByDescending(same => same.Count())
            .ThenByDescending(same => same.Max())
            .First().Key;
        var last = deposits.Max();
        var next = OnDay(month, day);
        while (next <= today || last > next.AddDays(-DepositEarlyDays))
        {
            month = month.AddMonths(1);
            next = OnDay(month, day);
        }

        return next;
    }

    private static DateOnly NextStart(IReadOnlyList<Payment> payments, DateOnly today, HouseholdMonths months)
    {
        var came = payments
            .Where(payment => payment.Transaction.Date <= today)
            .SelectMany(payment => payment.Parts)
            .Where(part => part.DepositPerson is not null)
            .Max(part => part.DepositMonth);
        var month = months.Of(today).AddMonths(1);
        while (came >= month)
        {
            month = month.AddMonths(1);
        }

        return months.StartOf(month);
    }

    private static List<DateOnly> Deposits(IReadOnlyList<Payment> payments, DateOnly today) => payments
        .Where(payment => payment.Transaction.Date <= today
            && payment.Transaction.Date > today.AddMonths(-MonthsLookedAt)
            && payment.Parts.Any(part => part.DepositPerson is not null))
        .Select(payment => payment.Transaction.Date)
        .ToList();

    private static bool DepositAwaited(IReadOnlyList<Payment> payments, DateOnly known, DateOnly today, HouseholdMonths months) =>
        Deposits(payments, known).Count > 0 && NextDeposit(payments, known, months) <= today;

    private static DateOnly KnownTo(CountedBalance counted, AccountHistory history, DateOnly today)
    {
        var typed = counted.From.Date;
        var stated = history.Files.Where(file => file.Last <= today).Select(file => (DateOnly?)file.Last).Max();
        return stated is { } last && last > typed && BalanceCount.Cover(history, typed, last).Cover == StatementCover.Whole
            ? last
            : typed;
    }

    private static List<MoveBill> ToCome(MoveInput input, DateOnly today, DateOnly next)
    {
        var paid = input.Payments.SpentPerLine(today);
        var bills = new List<MoveBill>();
        foreach (var line in input.Lines.Where(line => line.PaidFromJoint && line.Kind == LineKind.Bill
            && !(today >= line.StoppedFrom)))
        {
            var rhythm = (line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue))?.Rhythm;
            if (rhythm is not { } every)
            {
                continue;
            }

            var dates = paid[line.Id].Where(part => part.Amount > 0).Select(part => part.Date).Distinct().Order().ToList();
            if (every.Months > 1)
            {
                var bill = Float.For(line, dates.Count > 0 ? dates[^1] : null,
                    input.DueMonths.TryGetValue(line.Id, out var month) ? month : null, today, input.Household);
                if (bill.Next is { } due && due < next)
                {
                    Add(line, due, bill.Amount);
                }
            }
            else if (dates.Count == 0)
            {
                var first = line.On(today) is null ? line.Versions.Min(version => version.From) ?? today : today;
                if (first < next)
                {
                    Add(line, first, line.On(first)?.Amount ?? 0m);
                }
            }
            else if (every.Weeks > 0)
            {
                var late = Math.Min(LateDays, every.Weeks * 7 / 2);
                for (var day = every.Next(dates[^1]); day < next; day = every.Next(day))
                {
                    if (day >= today.AddDays(-late))
                    {
                        Add(line, day, line.On(day)?.Amount ?? 0m);
                    }
                }
            }
            else if (InPieces(paid[line.Id].Where(part => part.Amount > 0).Select(part => part.Date), today))
            {
                var since = input.Household.IsCalendar
                    ? next.AddMonths(-1)
                    : input.Household.StartOf(input.Household.Of(next).AddMonths(-1));
                var spent = paid[line.Id].Where(part => part.Date >= since).Sum(part => part.Amount);
                var end = next.AddDays(-1);
                Add(line, end, (line.On(end)?.Amount ?? 0m) - spent);
            }
            else
            {
                var day = UsualDay(dates);
                var last = dates[^1];
                var covered = new[] { -1, 0, 1 }
                    .Select(shift => FirstOf(last).AddMonths(shift))
                    .MinBy(month => Math.Abs(OnDay(month, day).DayNumber - last.DayNumber));
                for (var month = covered.AddMonths(1); OnDay(month, day) < next; month = month.AddMonths(1))
                {
                    var date = OnDay(month, day);
                    if (date >= today.AddDays(-LateDays))
                    {
                        Add(line, date, line.On(date)?.Amount ?? 0m);
                    }
                }
            }
        }

        return bills.OrderBy(bill => bill.Date).ThenBy(bill => bill.Name, StringComparer.Ordinal).ToList();

        void Add(BudgetLine line, DateOnly date, decimal amount)
        {
            if (amount > 0)
            {
                bills.Add(new MoveBill(line.Id, line.Title, date, amount));
            }
        }
    }

    private static bool InPieces(IEnumerable<DateOnly> payments, DateOnly today)
    {
        var month = FirstOf(today);
        var counts = payments
            .Where(date => date >= month.AddMonths(-MonthsLookedAt) && date < month)
            .GroupBy(FirstOf)
            .Select(same => same.Count())
            .Order()
            .ToList();
        return counts.Count > 0 && counts[counts.Count / 2] > 1;
    }

    private static int UsualDay(IReadOnlyList<DateOnly> dates)
    {
        var last = DayInMonth(dates[^1]);
        var shifts = dates.TakeLast(MonthsLookedAt)
            .Select(date => ((DayInMonth(date) - last + 46) % 31) - 15)
            .Order()
            .ToList();
        return ((last + shifts[shifts.Count / 2] + 30) % 31) + 1;
    }

    private static int DayInMonth(DateOnly date) =>
        date.Day == DateTime.DaysInMonth(date.Year, date.Month) ? 31 : date.Day;

    private sealed class Paid(long paymentId, MoveBill bill)
    {
        public long PaymentId => paymentId;

        public MoveBill Bill => bill;

        public decimal Open { get; set; } = bill.Amount;
    }

    private static (List<MoveBill> ComeBack, List<MoveBill> Kept) ComeBack(MoveInput input, DateOnly today)
    {
        var joint = input.Joint.Select(state => state.Account.Id).ToHashSet();
        var lines = input.Lines
            .Where(line => line.PaidFromJoint && (line.Kind == LineKind.Reserve
                || (line.Kind == LineKind.Bill && line.Versions.Any(version => version.Rhythm.Months > 1))))
            .ToDictionary(line => line.Id);
        var from = today.AddDays(-MatchedDays);
        var own = input.Payments
            .Where(payment => joint.Contains(payment.AccountId)
                && payment.Transaction.Date >= from && payment.Transaction.Date <= today)
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();
        var parts = own
            .SelectMany(payment => payment.Parts
                .Where(part => part.LineId is { } id && lines.ContainsKey(id))
                .Select(part => (payment.Id, LineId: part.LineId!.Value, payment.Transaction.Date, Amount: -part.Amount)))
            .ToList();
        var paid = parts
            .Where(part => part.Amount > 0 && Rare(lines[part.LineId], part.Date))
            .Select(part => new Paid(part.Id,
                new MoveBill(part.LineId, lines[part.LineId].Title, part.Date, part.Amount)))
            .ToList();
        foreach (var returned in parts.Where(part => part.Amount < 0))
        {
            Take(paid.Where(item => item.Bill.LineId == returned.LineId), -returned.Amount);
        }

        var linked = input.Linked.ToLookup(link => link.PaymentId, link => link.TransferId);
        var used = input.Linked.Select(link => link.TransferId).ToHashSet();

        var kept = new List<(MoveBill Bill, DateOnly Until)>();
        foreach (var transfer in own)
        {
            var amount = transfer.Parts
                .Where(part => part.LineId is null && part.OtherAccountId == input.Savings.Account.Id)
                .Sum(part => part.Amount);
            if (amount == 0m)
            {
                continue;
            }

            var date = transfer.Transaction.Date;
            var listed = paid
                .Where(item => item.Open > 0 && item.Bill.Date <= date && item.Bill.Date >= date.AddDays(-ListedDays)
                    && (!linked.Contains(item.PaymentId) || linked[item.PaymentId].Contains(transfer.Id)))
                .ToList();
            var keptThen = kept.Where(item => item.Until > date).Sum(item => item.Bill.Amount);
            if (WasTheMove(input, date, amount, listed, keptThen) is { } move)
            {
                var left = move.Took;
                foreach (var item in move.Bills)
                {
                    var taken = Math.Min(item.Open, left);
                    if (taken > 0)
                    {
                        kept.Add((item.Bill with { Amount = taken }, move.Until));
                        item.Open -= taken;
                        left -= taken;
                    }
                }
            }
            else if (amount > 0 && !used.Contains(transfer.Id))
            {
                Take(paid.Where(item => item.Bill.Date <= date.AddDays(AheadDays)
                    && !linked.Contains(item.PaymentId)), amount);
            }
        }

        var open = paid
            .Where(item => item.Open > 0 && item.Bill.Date >= today.AddDays(-ListedDays)
                && !linked.Contains(item.PaymentId))
            .Select(item => item.Bill with { Amount = item.Open })
            .ToList();
        return (open, kept.Where(item => item.Until > today).Select(item => item.Bill).ToList());
    }

    private static (DateOnly Until, List<Paid> Bills, decimal Took)? WasTheMove(
        MoveInput input, DateOnly date, decimal amount, IReadOnlyList<Paid> listed, decimal kept)
    {
        for (var known = date; known >= date.AddDays(-FreshDays); known = known.AddDays(-1))
        {
            var bills = listed.Where(item => item.Bill.Date <= known).ToList();
            var then = input with
            {
                Payments = input.Payments.Where(payment => payment.Transaction.Date <= known).ToList(),
            };
            if (bills.Count == 0 || DepositAwaited(then.Payments, known, date, input.Household))
            {
                continue;
            }

            var after = known == date ? amount : 0m;
            if (Counted(input.Joint, known) is not { } joint || Counted([input.Savings], known) is not { } savings)
            {
                continue;
            }

            var took = Math.Min(bills.Sum(item => item.Open), Math.Max(0m, savings + after));
            var next = NextDeposit(then.Payments, date, input.Household);
            var costs = ToCome(then, date, next).Sum(bill => bill.Amount);
            if (took > 0 && StaysOn(input.Stays, date)
                .Any(stays => Math.Abs(Tens(joint - after - stays - costs - kept) - took + amount) < 10m))
            {
                return (next, bills, took);
            }
        }

        return null;
    }

    private static decimal? Counted(IReadOnlyList<AccountState> accounts, DateOnly date)
    {
        var sum = 0m;
        foreach (var state in accounts)
        {
            if (BalanceCount.On(state.Typed, state.History, date) is not { } counted)
            {
                return null;
            }

            sum += counted.Amount;
        }

        return sum;
    }

    private static IEnumerable<decimal> StaysOn(IReadOnlyList<StaysSet> set, DateOnly date) => set
        .Where(stays => stays.Date == date)
        .Select(stays => stays.Amount)
        .Prepend(set.LastOrDefault(stays => stays.Date < date)?.Amount ?? DefaultStays);

    private static void Take(IEnumerable<Paid> items, decimal amount)
    {
        foreach (var item in items.Where(item => item.Open > 0))
        {
            var taken = Math.Min(item.Open, amount);
            item.Open -= taken;
            amount -= taken;
        }
    }

    private static bool Rare(BudgetLine line, DateOnly date) =>
        line.Kind == LineKind.Reserve || Bills.Budgeted(line, date).Rhythm.Months > 1;

    private static DateOnly FirstOf(DateOnly date) => new(date.Year, date.Month, 1);

    private static DateOnly OnDay(DateOnly month, int day) =>
        new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
}
