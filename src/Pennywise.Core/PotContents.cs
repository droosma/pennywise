namespace Pennywise.Core;

public sealed record PotInput(Account Account, CountedBalance? Balance, decimal Buffer, IReadOnlyList<BudgetLine> Lines,
    IReadOnlyList<Payment> Payments, IReadOnlyDictionary<long, int> DueMonths,
    IReadOnlyDictionary<long, ReserveStart> ReserveStarts, int OpenQuestions,
    int Groups = 0, int Proposals = 0, HouseholdMonths? Months = null,
    ILookup<long, (DateOnly Date, decimal Amount)>? Moved = null, IReadOnlyList<Leaving>? Leaving = null);

public sealed record Leaving(string To, decimal Amount);

public sealed record ReserveUse(DateOnly Date, decimal Amount);

public sealed record ReserveLine(long LineId, string Name, decimal Held, decimal Target, bool Full, decimal Shortage,
    ReserveUse? LastUse, decimal Extra = 0m);

public abstract record Doubt
{
    private Doubt()
    {
    }

    public sealed record OldBalance(int Days) : Doubt;

    public sealed record Uncovered(Coverage Coverage) : Doubt;

    public sealed record OpenQuestions(int Count) : Doubt;

    public sealed record Grouped(int Count) : Doubt;

    public sealed record Proposed(int Count) : Doubt;

    public sealed record NothingKnown(IReadOnlyList<FloatLine> Bills) : Doubt;

    public sealed record Late(FloatLine Bill) : Doubt;

    public sealed record StartUnknown(IReadOnlyList<ReserveLine> Reserves) : Doubt;
}

public sealed record PotContents(string Name, decimal? Balance, DateOnly? BalanceDate, decimal Bills, decimal ReservesHeld,
    decimal Buffer, decimal? NoPurpose, IReadOnlyList<FloatLine> BillLines, IReadOnlyList<ReserveLine> ReserveLines,
    IReadOnlyList<Doubt> Doubts, DateOnly Today,
    HouseholdMonths? Months = null, decimal Extra = 0m, IReadOnlyList<Leaving>? Leaving = null)
{
    internal const int FreshDays = 14;

    private const int ComingUpCount = 3;

    public decimal ToMove => Leaving?.Sum(leaving => leaving.Amount) ?? 0m;

    public decimal MustStay => Bills + ReservesHeld + Extra + ToMove + Buffer;

    public IReadOnlyList<FloatLine> ComingUp => BillLines
        .Where(bill => bill.Next is not null && bill.Basis != FloatBasis.Overdue)
        .OrderBy(MonthOf)
        .ThenByDescending(bill => bill.Amount)
        .Take(ComingUpCount)
        .OrderBy(bill => bill.Next)
        .ToList();

    public DateOnly MonthOf(FloatLine bill) => bill.Basis == FloatBasis.DueMonth
        ? bill.Next!.Value
        : (Months ?? HouseholdMonths.Calendar).Of(bill.Next!.Value);
}

public static class Pots
{
    public static PotContents Contents(PotInput input, DateOnly today)
    {
        var lines = input.Lines
            .Where(line => line.PaidFromJoint && !(today >= line.StoppedFrom))
            .ToList();
        var paid = input.Payments.SpentPerLine(today);

        var bills = lines
            .Where(line => line.Kind == LineKind.Bill)
            .Select(line => Bill(line, paid[line.Id].Where(part => part.Amount > 0).Max(part => (DateOnly?)part.Date),
                input.DueMonths.TryGetValue(line.Id, out var month) ? month : null, today, input.Months))
            .OfType<FloatLine>()
            .OrderByDescending(bill => bill.Amount)
            .ThenBy(bill => bill.Name, StringComparer.Ordinal)
            .ToList();

        var startUnknown = new List<ReserveLine>();
        var reserves = new List<ReserveLine>();
        foreach (var line in lines.Where(line => line.SavesUp))
        {
            var known = input.ReserveStarts.GetValueOrDefault(line.Id);
            var moved = input.Moved?[line.Id].Where(move => move.Date <= today).ToList() ?? [];
            var reserve = Reserve(line, known, paid[line.Id].ToList(), moved, today, input.Months);
            reserves.Add(reserve);
            if (known is null)
            {
                startUnknown.Add(reserve);
            }
        }

        reserves = reserves.OrderByDescending(reserve => reserve.Target)
            .ThenBy(reserve => reserve.Name, StringComparer.Ordinal)
            .ToList();

        var billsTotal = bills.Sum(bill => bill.MustStay);
        var extra = reserves.Sum(reserve => reserve.Extra);
        var held = reserves.Sum(reserve => Math.Max(0m, reserve.Held)) - extra;
        var balance = input.Balance?.Amount;
        var leaving = input.Leaving?.Sum(transfer => transfer.Amount) ?? 0m;
        return new PotContents(input.Account.Name, balance, input.Balance?.From.Date, billsTotal, held, input.Buffer,
            balance - billsTotal - held - extra - leaving - input.Buffer, bills, reserves,
            Doubts(input, bills, startUnknown, today), today, input.Months, extra, input.Leaving);
    }

    private static FloatLine? Bill(BudgetLine line, DateOnly? lastPaid, int? dueMonth, DateOnly today, HouseholdMonths? months)
    {
        var bill = Float.For(line, lastPaid, dueMonth, today, months);
        var monthly = (line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue))?.Rhythm.Months == 1;
        return bill.MustStay == 0 && (monthly || bill.Amount == 0) ? null : bill with { MustStay = Cents(bill.MustStay) };
    }

    private static ReserveLine Reserve(BudgetLine line, ReserveStart? known,
        IReadOnlyList<(DateOnly Date, decimal Amount)> spent, IReadOnlyList<(DateOnly Date, decimal Amount)> moved,
        DateOnly today, HouseholdMonths? months)
    {
        var start = Reserves.StartOf(line, known, [.. spent, .. moved], today, months);
        var state = Reserves.On(line, start.Date, start.Amount, spent, today, months, moved);
        var use = spent
            .Where(payment => payment.Amount > 0 && payment.Date >= start.Date)
            .GroupBy(payment => payment.Date)
            .OrderBy(day => day.Key)
            .Select(day => new ReserveUse(day.Key, day.Sum(payment => payment.Amount)))
            .LastOrDefault();

        return new ReserveLine(line.Id, line.Title, Cents(state.Balance), Cents(state.Target), state.FullOn is not null,
            Cents(state.Shortage), use, state.Extra);
    }

    private static List<Doubt> Doubts(PotInput input, IReadOnlyList<FloatLine> bills,
        IReadOnlyList<ReserveLine> startUnknown, DateOnly today)
    {
        var doubts = new List<Doubt>();
        if (input.Balance is { } balance)
        {
            var newest = input.Payments
                .Select(payment => payment.Transaction.Date)
                .Where(date => date <= today)
                .Append(balance.From.Date)
                .Max();
            var days = today.DayNumber - newest.DayNumber;
            if (days > PotContents.FreshDays)
            {
                doubts.Add(new Doubt.OldBalance(days));
            }

            if (balance.Coverage.Cover != StatementCover.Whole)
            {
                doubts.Add(new Doubt.Uncovered(balance.Coverage));
            }
        }

        if (input.OpenQuestions > 0)
        {
            doubts.Add(new Doubt.OpenQuestions(input.OpenQuestions));
        }

        if (input.Groups > 0)
        {
            doubts.Add(new Doubt.Grouped(input.Groups));
        }

        if (input.Proposals > 0)
        {
            doubts.Add(new Doubt.Proposed(input.Proposals));
        }

        doubts.AddRange(bills.Where(bill => bill.Basis == FloatBasis.Overdue).Select(bill => new Doubt.Late(bill)));
        var unknown = bills.Where(bill => bill.Basis == FloatBasis.NothingKnown).ToList();
        if (unknown.Count > 0)
        {
            doubts.Add(new Doubt.NothingKnown(unknown));
        }

        if (startUnknown.Count > 0)
        {
            doubts.Add(new Doubt.StartUnknown(startUnknown));
        }

        return doubts;
    }

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
