namespace Pennywise.Core;

public sealed record PlacedPart(decimal Amount, long? LineId, long? OtherAccountId, string? Reason, string? UserId, long? RuleId,
    long? SettlementId = null, string? DepositPerson = null, DateOnly? DepositMonth = null, bool Unknown = false, bool ByPurpose = false,
    InEvent? Event = null, bool WentBack = false)
{
    public bool Answered => UserId is not null && !ByPurpose;
}

public sealed record Payment(long Id, long AccountId, BankTransaction Transaction, IReadOnlyList<PlacedPart> Parts)
{
    public bool ToDo => Parts.Count == 0 || Parts.Any(part => part.Unknown);
}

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

public sealed record PaymentFilter(long? LineId = null, long? RuleId = null, DateOnly? From = null, DateOnly? Until = null, string? Search = null, long? AccountId = null,
    PaymentKind? Kind = null, string? Owner = null, IReadOnlyList<long>? LineIds = null,
    long? ShopOf = null, IReadOnlyList<long>? Ids = null, long? EventId = null);

public enum PaymentKind { ToDo, OwnAccounts, NotInTheBudget, ToComeBack }

public sealed record MonthTotal(DateOnly Month, decimal Out, decimal In);

public sealed record ListedPayment(Payment Payment, IReadOnlyList<PlacedPart> Parts, decimal Amount);

public sealed record PaymentList(IReadOnlyList<ListedPayment> Rows)
{
    public decimal Total => Rows.Sum(row => row.Amount);

    public IReadOnlyList<ListedPayment> Unplaced => Rows.Where(row => row.Parts.Count == 0).ToList();

    public IReadOnlyList<MonthTotal> Months(bool withTransfers, HouseholdMonths? months = null) => Rows
        .GroupBy(row => (months ?? HouseholdMonths.Calendar).Of(row.Payment.Transaction.Date))
        .OrderByDescending(month => month.Key)
        .Select(month =>
        {
            var amounts = month.Select(row => row.Amount - row.Parts
                .Where(part => part.LineId is null && (part.Event is not null || (!withTransfers && part.OtherAccountId is not null)))
                .Sum(part => part.Amount)).ToList();
            return new MonthTotal(month.Key, amounts.Where(amount => amount < 0).Sum(), amounts.Where(amount => amount > 0).Sum());
        })
        .ToList();

    public static PaymentList Of(
        IEnumerable<Payment> payments, PaymentFilter filter, Naming? naming = null, IReadOnlyList<BudgetLine>? lines = null,
        IReadOnlyList<Account>? accounts = null)
    {
        var holders = accounts is null || filter is not { Kind: PaymentKind.ToDo, Owner: { } person }
            ? null
            : accounts.Where(account => account.Owner == person).Select(account => account.Id).ToHashSet();
        filter = holders is null ? filter : filter with { Owner = null };
        var known = (lines ?? []).ToDictionary(line => line.Id);
        return new(payments
            .Where(payment => !(payment.Transaction.Date < filter.From) && !(payment.Transaction.Date > filter.Until))
            .Where(payment => Found(payment, filter.Search, naming ?? Naming.None, known))
            .Where(payment => filter.AccountId is not { } account || payment.AccountId == account)
            .Where(payment => filter.RuleId is not { } rule || payment.Parts.Any(part => part.RuleId == rule))
            .Where(payment => filter.Kind is not { } kind || Is(payment, kind))
            .Where(payment => holders is null || holders.Contains(payment.AccountId))
            .Where(payment => filter.Ids is not { } ids || ids.Contains(payment.Id))
            .Where(payment => filter.EventId is not { } held || payment.Parts.Any(part => part.Event?.Id == held))
            .Select(payment => Listed(payment, filter, known))
            .OfType<ListedPayment>()
            .OrderByDescending(row => row.Payment.Transaction.Date)
            .ThenByDescending(row => row.Payment.Id)
            .ToList());
    }

    private static bool Is(Payment payment, PaymentKind kind) => kind switch
    {
        PaymentKind.ToDo => payment.ToDo,
        PaymentKind.ToComeBack => true,
        PaymentKind.OwnAccounts => payment.Parts.Any(part => part.OtherAccountId is not null),
        _ => payment.Parts.Any(part => part is { LineId: null, OtherAccountId: null, DepositPerson: null, Unknown: false, Event: null }),
    };

    private static ListedPayment? Listed(Payment payment, PaymentFilter filter, Dictionary<long, BudgetLine> lines)
    {
        var wanted = filter.LineIds ?? (filter.LineId is { } one ? [one] : null);
        if (wanted is null && filter.Owner is null)
        {
            return new ListedPayment(payment, payment.Parts, payment.Transaction.Amount);
        }

        var parts = payment.Parts
            .Where(part => wanted is null || (part.LineId is { } chosen && wanted.Contains(chosen)))
            .Where(part => filter.Owner is not { } owner || part.DepositPerson == owner
                || (part.LineId is { } id && lines.TryGetValue(id, out var line) && line.Owner == owner))
            .ToList();
        return parts.Count == 0 ? null : new ListedPayment(payment, parts, parts.Sum(part => part.Amount));
    }

    private static bool Found(Payment payment, string? search, Naming naming, Dictionary<long, BudgetLine> lines)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;

        var transaction = payment.Transaction;
        var readable = naming.Of(transaction);
        var onLines = payment.Parts
            .Select(part => part.LineId is { } id ? lines.GetValueOrDefault(id) : null)
            .OfType<BudgetLine>()
            .SelectMany(line => new[] { line.Title, $"{line.Group} · {line.Title}", $"{line.Group} {line.Title}" });
        return new[]
            {
                readable.Title, readable.Line, transaction.CounterName, transaction.Description,
                transaction.CounterAccount, transaction.Reference, transaction.Mandate, transaction.CreditorId,
            }
            .Concat(onLines)
            .Concat(payment.Parts.Select(part => part.Reason))
            .Concat(payment.Parts.Select(part => part.Event?.Name))
            .Any(text => text?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true)
            || IsAmount(payment, search);
    }

    private static bool IsAmount(Payment payment, string search)
    {
        var typed = Digits(WithDecimalComma(search.Trim()));
        return typed.Length > 0 && typed.All(character => char.IsAsciiDigit(character) || character == ',')
            && payment.Parts.Select(part => part.Amount).Append(payment.Transaction.Amount)
                .Select(amount => Digits(Money.Euro(Math.Abs(amount))))
                .Any(amount => typed.Contains(',')
                    ? amount.StartsWith(typed, StringComparison.Ordinal)
                    : amount.Split(',')[0] == typed);
    }

    private static string WithDecimalComma(string search)
    {
        var dot = search.LastIndexOf('.');
        var cents = search.Length - dot - 1;
        return dot >= 0 && cents is 1 or 2 ? $"{search[..dot]},{search[(dot + 1)..]}" : search;
    }

    private static string Digits(string amount) =>
        string.Concat(amount.Where(character => !char.IsWhiteSpace(character) && character is not ('€' or '.' or '-' or '−' or '+')));
}
