namespace Pennywise.Core;

public sealed record BillPart(long LineId, decimal Amount);

public sealed record BillParts(long Id, string PartyKey, IReadOnlyList<BillPart> Parts, DateOnly? From);

public sealed record Divided(IReadOnlyList<(long LineId, decimal Amount)> Parts, decimal Unknown);

public static class Bills
{
    private const decimal Rounding = 0.02m;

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

    public static string? PartyKey(BankTransaction transaction)
    {
        if (!string.IsNullOrWhiteSpace(transaction.CreditorId))
        {
            return transaction.CreditorId.Trim();
        }

        var account = Account.Normalize(transaction.CounterAccount);
        return account.Length > 0 ? account : null;
    }

    public static int OpenQuestions(IEnumerable<Payment> payments) =>
        payments
            .Where(payment => payment.Parts.Any(part => part.Unknown))
            .Select(payment => PartyKey(payment.Transaction)?.ToUpperInvariant() ?? $"#{payment.Id}")
            .Distinct()
            .Count();
}
