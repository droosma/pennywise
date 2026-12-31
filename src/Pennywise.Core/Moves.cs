namespace Pennywise.Core;

public sealed record JointAccountState(Account Account, IReadOnlyList<Balance> Typed, AccountHistory History);

public sealed record MoveInput(
    IReadOnlyList<JointAccountState> Joint, Account Savings, decimal? SavingsBalance, decimal Stays,
    IReadOnlyList<BudgetLine> Lines, IReadOnlyList<Payment> Payments, IReadOnlyList<Linked> Linked,
    IReadOnlyDictionary<long, int> DueMonths);

public sealed record MoveBill(long LineId, string Name, DateOnly Date, decimal Amount);

public abstract record Move(Account Savings)
{
    public sealed record NeedsBalance(Account Savings, Account Account, DateOnly? KnownTo) : Move(Savings);

    public sealed record Answer(
        Account Savings, long JointId, decimal Balance, DateOnly BalanceDate, decimal Stays, DateOnly NextDeposit,
        IReadOnlyList<MoveBill> ToCome, IReadOnlyList<MoveBill> ComeBack, decimal BackNotThere) : Move(Savings)
    {
        private decimal Free => Balance - Stays - ToCome.Sum(bill => bill.Amount);

        public decimal CanGo => Moves.Tens(Free);

        public decimal Missing => Math.Max(0m, -Free);

        public decimal MayComeBack => ComeBack.Sum(bill => bill.Amount) - BackNotThere;

        public decimal Net => CanGo - MayComeBack;

        public decimal RoundedOff => Math.Max(0m, Free) - CanGo;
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
        if (input.Joint.Count == 0 || input.Joint.Any(joint => joint.Account.Id == input.Savings.Id))
        {
            return null;
        }

        var newest = input.Payments.Select(payment => payment.Transaction.Date)
            .Where(date => date <= today)
            .DefaultIfEmpty(DateOnly.MinValue)
            .Max();
        var balance = 0m;
        var known = today;
        foreach (var joint in input.Joint)
        {
            var counted = BalanceCount.On(joint.Typed, joint.History, today);
            var to = counted is null || counted.From.Date > today ? (DateOnly?)null : KnownTo(counted, joint.History, today);
            if (to is not { } date || today.DayNumber - date.DayNumber > FreshDays || date < newest)
            {
                return new Move.NeedsBalance(input.Savings, joint.Account, to);
            }

            balance += counted!.Amount;
            known = date < known ? date : known;
        }

        var next = NextDeposit(input.Payments, today);
        var toCome = ToCome(input, today, next);
        var comeBack = ComeBack(input, today);
        if (comeBack.Count > 0 && input.SavingsBalance is null)
        {
            return new Move.NeedsBalance(input.Savings, input.Savings, null);
        }

        var back = comeBack.Sum(bill => bill.Amount);
        var notThere = Math.Max(0m, back - Math.Max(0m, input.SavingsBalance ?? 0m));
        return new Move.Answer(input.Savings, input.Joint[0].Account.Id, balance, known, input.Stays, next, toCome, comeBack, notThere);
    }

    public static DateOnly NextDeposit(IReadOnlyList<Payment> payments, DateOnly today)
    {
        var deposits = payments
            .Where(payment => payment.Transaction.Date <= today
                && payment.Transaction.Date > today.AddMonths(-MonthsLookedAt)
                && payment.Parts.Any(part => part.DepositPerson is not null))
            .Select(payment => payment.Transaction.Date)
            .ToList();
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

    private static DateOnly? KnownTo(CountedBalance counted, AccountHistory history, DateOnly today)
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
                    input.DueMonths.TryGetValue(line.Id, out var month) ? month : null, today);
                if (bill.Next is { } due && due < next)
                {
                    Add(line, due, bill.Amount);
                }
            }
            else if (dates.Count == 0)
            {
                Add(line, today, line.On(today)?.Amount ?? 0m);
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
                var since = next.AddMonths(-1);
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
        var last = dates[^1].Day;
        var shifts = dates.TakeLast(MonthsLookedAt)
            .Select(date => ((date.Day - last + 45) % 30) - 15)
            .Order()
            .ToList();
        return ((last + shifts[shifts.Count / 2] + 29) % 30) + 1;
    }

    private sealed class Paid(long paymentId, MoveBill bill)
    {
        public long PaymentId => paymentId;

        public MoveBill Bill => bill;

        public decimal Open { get; set; } = bill.Amount;
    }

    private static List<MoveBill> ComeBack(MoveInput input, DateOnly today)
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

        var linked = input.Linked.Select(link => link.PaymentId).ToHashSet();
        var used = input.Linked.Select(link => link.TransferId).ToHashSet();
        foreach (var item in paid.Where(item => linked.Contains(item.PaymentId)))
        {
            item.Open = 0m;
        }

        foreach (var transfer in own)
        {
            var amount = transfer.Parts
                .Where(part => part.LineId is null && part.OtherAccountId == input.Savings.Id)
                .Sum(part => part.Amount);
            if (amount == 0m || used.Contains(transfer.Id))
            {
                continue;
            }

            var date = transfer.Transaction.Date;
            var before = paid.Where(item => item.Bill.Date <= date && item.Open > 0).ToList();
            if (before.Count > 0 && WasTheMove(input, date, amount, before.Sum(item => item.Open)))
            {
                before.ForEach(item => item.Open = 0m);
            }
            else if (amount > 0)
            {
                Take(paid.Where(item => item.Bill.Date <= date.AddDays(AheadDays)), amount);
            }
        }

        return paid
            .Where(item => item.Open > 0 && item.Bill.Date >= today.AddDays(-ListedDays))
            .Select(item => item.Bill with { Amount = item.Open })
            .ToList();
    }

    private static bool WasTheMove(MoveInput input, DateOnly date, decimal amount, decimal open)
    {
        var balance = 0m;
        foreach (var joint in input.Joint)
        {
            if (BalanceCount.On(joint.Typed, joint.History, date) is not { } counted)
            {
                return false;
            }

            balance += counted.Amount;
        }

        var then = input with { Payments = input.Payments.Where(payment => payment.Transaction.Date <= date).ToList() };
        var costs = ToCome(then, date, NextDeposit(then.Payments, date)).Sum(bill => bill.Amount);
        var canGo = Tens(balance - amount - input.Stays - costs);
        return Math.Abs(canGo - open + amount) < 10m;
    }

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
