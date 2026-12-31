namespace Pennywise.Core;

public sealed record BankTransaction(
    string Account,
    string Reference,
    DateOnly Date,
    decimal Amount,
    string CounterAccount,
    string CounterName,
    string Method,
    string Description,
    string? Mandate,
    string? CreditorId);

public sealed record StoredTransaction(long Id, long AccountId, BankTransaction Transaction);

public sealed record RowError(int Row, string Message, IReadOnlyList<string>? Named = null);
