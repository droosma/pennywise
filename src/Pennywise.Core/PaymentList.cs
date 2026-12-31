namespace Pennywise.Core;

public sealed record PlacedPart(decimal Amount, long? LineId, long? OtherAccountId, string? Reason, string? UserId, long? RuleId,
    long? SettlementId = null, string? DepositPerson = null, DateOnly? DepositMonth = null, bool Unknown = false);

public sealed record Payment(long Id, long AccountId, BankTransaction Transaction, IReadOnlyList<PlacedPart> Parts);

internal static class Spending
{
    public static ILookup<long, (DateOnly Date, decimal Amount)> SpentPerLine(this IEnumerable<Payment> payments, DateOnly until) =>
        payments
            .Where(payment => payment.Transaction.Date <= until)
            .SelectMany(payment => payment.Parts
                .Where(part => part.LineId is not null)
                .Select(part => (LineId: part.LineId!.Value, payment.Transaction.Date, Amount: -part.Amount)))
            .ToLookup(part => part.LineId, part => (part.Date, part.Amount));
}

public sealed record PaymentFilter(long? LineId = null, long? RuleId = null, DateOnly? From = null, DateOnly? Until = null, string? Search = null, long? AccountId = null);

public sealed record ListedPayment(Payment Payment, IReadOnlyList<PlacedPart> Parts, decimal Amount);

public sealed record PaymentList(IReadOnlyList<ListedPayment> Rows)
{
    public decimal Total => Rows.Sum(row => row.Amount);

    public IReadOnlyList<ListedPayment> Unplaced => Rows.Where(row => row.Parts.Count == 0).ToList();

    public static PaymentList Of(
        IEnumerable<Payment> payments, PaymentFilter filter, Naming? naming = null) => new(
        payments
            .Where(payment => !(payment.Transaction.Date < filter.From) && !(payment.Transaction.Date > filter.Until))
            .Where(payment => Found(payment.Transaction, filter.Search, naming ?? Naming.None))
            .Where(payment => filter.AccountId is not { } account || payment.AccountId == account)
            .Where(payment => filter.RuleId is not { } rule || payment.Parts.Any(part => part.RuleId == rule))
            .Where(payment => filter.LineId is not { } line || payment.Parts.Any(part => part.LineId == line))
            .Select(payment => Listed(payment, filter.LineId))
            .OrderByDescending(row => row.Payment.Transaction.Date)
            .ThenByDescending(row => row.Payment.Id)
            .ToList());

    private static ListedPayment Listed(Payment payment, long? lineId)
    {
        if (lineId is null)
        {
            return new ListedPayment(payment, payment.Parts, payment.Transaction.Amount);
        }

        var parts = payment.Parts.Where(part => part.LineId == lineId).ToList();
        return new ListedPayment(payment, parts, parts.Sum(part => part.Amount));
    }

    private static bool Found(BankTransaction transaction, string? search, Naming naming)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;

        var readable = naming.Of(transaction);
        return new[]
            {
                readable.Title, readable.Line, transaction.CounterName, transaction.Description,
                transaction.CounterAccount, transaction.Reference, transaction.Mandate, transaction.CreditorId,
            }
            .Any(text => text?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true);
    }
}
