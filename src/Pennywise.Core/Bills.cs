namespace Pennywise.Core;

public sealed record BillPart(long LineId, decimal Amount);

public sealed record BillParts(long Id, string PartyKey, IReadOnlyList<BillPart> Parts, DateOnly? From);

public sealed record Divided(IReadOnlyList<(long LineId, decimal Amount)> Parts, decimal Unknown);

public sealed record Difference(Payment Payment, IReadOnlyList<BillPart> Parts, decimal Amount);

public static class Bills
{
    private const decimal Rounding = 0.02m;
    private const int DaysOff = 5;
    private const int FourWeeks = 28;
    private const double DaysEarly = 1.5;

    public static Divided Divide(decimal paid, BillParts parts)
    {
        var divided = parts.Parts.Select(part => (part.LineId, part.Amount)).ToList();
        var unknown = paid - divided.Sum(part => part.Amount);
        if (Math.Abs(unknown) > Rounding)
        {
            return new Divided(divided, unknown);
        }

        var largest = divided.IndexOf(divided.MaxBy(part => part.Amount));
        divided[largest] = (divided[largest].LineId, divided[largest].Amount + unknown);
        return new Divided(divided, 0m);
    }

    public static Placement.OnLines Place(decimal amount, BillParts parts)
    {
        var divided = Divide(-amount, parts);
        return new Placement.OnLines(divided.Parts.Select(part => (part.LineId, -part.Amount)).ToList(), -divided.Unknown);
    }

    public static BillParts? For(string partyKey, DateOnly date, IReadOnlyList<BillParts> known) =>
        known
            .Where(parts => parts.From <= date && string.Equals(parts.PartyKey, partyKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(parts => parts.From)
            .ThenByDescending(parts => parts.Id)
            .FirstOrDefault();

    public static string? PartyKey(BankTransaction transaction) => PartyNames.Key(transaction);

    public static IReadOnlyList<Difference> Differences(IEnumerable<Payment> payments) =>
        payments
            .Where(payment => payment.Parts.Any(part => part.Unknown))
            .GroupBy(payment => PartyKey(payment.Transaction)?.ToUpperInvariant() ?? $"#{payment.Id}")
            .Select(party => party.OrderBy(payment => payment.Transaction.Date).ThenBy(payment => payment.Id).First())
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .Select(payment => new Difference(
                payment,
                payment.Parts.Where(part => part.LineId is not null)
                    .Select(part => new BillPart(part.LineId!.Value, -part.Amount))
                    .ToList(),
                -payment.Parts.Where(part => part.Unknown).Sum(part => part.Amount)))
            .ToList();

    public static IReadOnlyList<Payment> PaidTo(Payment payment, IEnumerable<Payment> payments) =>
        PartyKey(payment.Transaction) is not { } party
            ? [payment]
            : payments
                .Where(other => other.Transaction.Amount < 0m
                    && string.Equals(PartyKey(other.Transaction), party, StringComparison.OrdinalIgnoreCase))
                .OrderBy(other => other.Transaction.Date)
                .ThenBy(other => other.Id)
                .ToList();

    public static DateOnly Since(Payment payment, IEnumerable<Payment> payments) =>
        PaidTo(payment, payments)
            .TakeWhile(other => other.Id != payment.Id)
            .Reverse()
            .TakeWhile(other => Math.Abs(other.Transaction.Amount - payment.Transaction.Amount) <= Rounding)
            .Select(other => other.Transaction.Date)
            .DefaultIfEmpty(payment.Transaction.Date)
            .Last();

    public static Payment? Before(Payment payment, IEnumerable<Payment> payments)
    {
        var paid = payments.ToList();
        var since = Since(payment, paid);
        return PaidTo(payment, paid)
            .TakeWhile(other => other.Id != payment.Id)
            .LastOrDefault(other => other.Transaction.Date < since);
    }

    public static bool Changed(Payment payment, IEnumerable<Payment> payments, decimal difference)
    {
        var paid = payments.ToList();
        return Before(payment, paid) is { } before
            && Math.Abs(before.Transaction.Amount - payment.Transaction.Amount - difference) <= Rounding;
    }

    public static AmountVersion Budgeted(BudgetLine line, DateOnly date)
    {
        var day = date >= line.StoppedFrom ? line.StoppedFrom.Value.AddDays(-1) : date;
        if (day < line.Start)
        {
            day = line.Start.Value;
        }

        return line.IgnoringStop(day)!;
    }

    public static bool SameRhythm(Rhythm line, IReadOnlyList<DateOnly> paid, Rhythm usual)
    {
        if (paid.Count < 2)
        {
            return line == usual;
        }

        var dates = paid.Order().ToList();
        var pairs = dates.Zip(dates.Skip(1), (one, next) => (One: one, Next: next)).ToList();
        if (line.Weeks > 0)
        {
            return Math.Abs(Middle(pairs.Select(Days)) - line.Weeks * 7) <= 1;
        }

        return !(line.Months == 1 && EveryFourWeeks(pairs))
            && Middle(pairs.Select(pair => Math.Abs(pair.Next.DayNumber - pair.One.AddMonths(line.Months).DayNumber))) <= DaysOff;
    }

    private static bool EveryFourWeeks(IReadOnlyList<(DateOnly One, DateOnly Next)> pairs) =>
        Math.Abs(Middle(pairs.Select(Days)) - FourWeeks) <= 1
        && pairs.Where(pair => Days(pair) <= FourWeeks + 1)
            .Average(pair => pair.One.AddMonths(1).DayNumber - pair.Next.DayNumber) > DaysEarly;

    private static int Days((DateOnly One, DateOnly Next) pair) => pair.Next.DayNumber - pair.One.DayNumber;

    private static int Middle(IEnumerable<int> values)
    {
        var ordered = values.Order().ToList();
        return ordered[ordered.Count / 2];
    }
}
