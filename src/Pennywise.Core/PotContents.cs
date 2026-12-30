namespace Pennywise.Core;

public sealed record PotInput(Account Account, Balance? Balance, decimal Buffer, IReadOnlyList<BudgetLine> Lines,
    IReadOnlyList<Payment> Payments, IReadOnlyDictionary<long, int> DueMonths,
    IReadOnlyDictionary<long, ReserveStart> ReserveStarts, int OpenQuestions);

public sealed record ReserveUse(DateOnly Date, decimal Amount);

public sealed record ReserveLine(long LineId, string Name, decimal Held, decimal Target, bool Full, decimal Shortage,
    ReserveUse? LastUse);

public abstract record Doubt
{
    private Doubt()
    {
    }

    public sealed record OldBalance(int Days) : Doubt;

    public sealed record PaymentsAfterBalance(int Count, DateOnly BalanceDate) : Doubt;

    public sealed record OpenQuestions(int Count) : Doubt;

    public sealed record NothingKnown(IReadOnlyList<FloatLine> Bills) : Doubt;

    public sealed record Late(FloatLine Bill) : Doubt;

    public sealed record StartUnknown(IReadOnlyList<ReserveLine> Reserves) : Doubt;
}

public sealed record PotContents(string Name, decimal? Balance, DateOnly? BalanceDate, decimal Bills, decimal ReservesHeld,
    decimal Buffer, decimal? NoPurpose, IReadOnlyList<FloatLine> BillLines, IReadOnlyList<ReserveLine> ReserveLines,
    IReadOnlyList<Doubt> Doubts, DateOnly Today)
{
    internal const int FreshDays = 14;

    private const int ComingUpCount = 3;

    public bool Fresh => BalanceDate is { } date && Today.DayNumber - date.DayNumber <= FreshDays;

    public decimal MustStay => Bills + ReservesHeld + Buffer;

    public IReadOnlyList<FloatLine> ComingUp => BillLines
        .Where(bill => bill.Next is not null && bill.Basis != FloatBasis.Overdue)
        .OrderBy(bill => bill.Next!.Value.Year)
        .ThenBy(bill => bill.Next!.Value.Month)
        .ThenByDescending(bill => bill.Amount)
        .Take(ComingUpCount)
        .OrderBy(bill => bill.Next)
        .ToList();
}

public static class Pots
{
    public static PotContents Contents(PotInput input, DateOnly today)
    {
        var lines = input.Lines
            .Where(line => line.Owner == BudgetView.Joint && !(today >= line.StoppedFrom))
            .ToList();
        var paid = input.Payments
            .Where(payment => payment.Transaction.Date <= today)
            .SelectMany(payment => payment.Parts
                .Where(part => part.LineId is not null)
                .Select(part => (LineId: part.LineId!.Value, payment.Transaction.Date, Amount: -part.Amount)))
            .ToLookup(part => part.LineId);

        var bills = lines
            .Where(line => line.Kind == LineKind.Bill)
            .Select(line => Bill(line, paid[line.Id].Where(part => part.Amount > 0).Max(part => (DateOnly?)part.Date),
                input.DueMonths.TryGetValue(line.Id, out var month) ? month : null, today))
            .OfType<FloatLine>()
            .OrderByDescending(bill => bill.Amount)
            .ThenBy(bill => bill.Name, StringComparer.Ordinal)
            .ToList();

        var startUnknown = new List<ReserveLine>();
        var reserves = new List<ReserveLine>();
        foreach (var line in lines.Where(line => line.Kind == LineKind.Reserve))
        {
            var known = input.ReserveStarts.GetValueOrDefault(line.Id);
            var reserve = Reserve(line, known, paid[line.Id].Select(part => (part.Date, part.Amount)).ToList(), today);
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
        var held = reserves.Sum(reserve => reserve.Held);
        var balance = input.Balance?.Amount;
        return new PotContents(input.Account.Name, balance, input.Balance?.Date, billsTotal, held, input.Buffer,
            balance - billsTotal - held - input.Buffer, bills, reserves, Doubts(input, bills, startUnknown, today), today);
    }

    private static FloatLine? Bill(BudgetLine line, DateOnly? lastPaid, int? dueMonth, DateOnly today)
    {
        var bill = Float.For(line, lastPaid, dueMonth, today);
        var monthly = (line.On(today) ?? line.Versions.MinBy(version => version.From ?? DateOnly.MinValue))?.Rhythm.Months == 1;
        return bill.MustStay == 0 && (monthly || bill.Amount == 0) ? null : bill with { MustStay = Cents(bill.MustStay) };
    }

    private static ReserveLine Reserve(BudgetLine line, ReserveStart? known,
        IReadOnlyList<(DateOnly Date, decimal Amount)> spent, DateOnly today)
    {
        var firstSpent = spent.Count == 0 ? today : spent.Min(payment => payment.Date);
        var start = known
            ?? new ReserveStart(firstSpent, line.On(today) is null ? 0m : Reserves.FullYear(line, firstSpent));
        var state = Reserves.On(line, start.Date, start.Amount, spent, today);
        var use = spent
            .Where(payment => payment.Amount > 0 && payment.Date >= start.Date)
            .GroupBy(payment => payment.Date)
            .OrderBy(day => day.Key)
            .Select(day => new ReserveUse(day.Key, day.Sum(payment => payment.Amount)))
            .LastOrDefault();
        var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";

        return new ReserveLine(line.Id, name, Cents(state.Balance), Cents(state.Target), state.FullOn is not null,
            Cents(state.Shortage), use);
    }

    private static List<Doubt> Doubts(PotInput input, IReadOnlyList<FloatLine> bills,
        IReadOnlyList<ReserveLine> startUnknown, DateOnly today)
    {
        var doubts = new List<Doubt>();
        if (input.Balance is { } balance)
        {
            var days = today.DayNumber - balance.Date.DayNumber;
            if (days > PotContents.FreshDays)
            {
                doubts.Add(new Doubt.OldBalance(days));
            }

            var after = input.Payments.Count(payment =>
                payment.AccountId == input.Account.Id && payment.Transaction.Date > balance.Date);
            if (after > 0)
            {
                doubts.Add(new Doubt.PaymentsAfterBalance(after, balance.Date));
            }
        }

        if (input.OpenQuestions > 0)
        {
            doubts.Add(new Doubt.OpenQuestions(input.OpenQuestions));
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
