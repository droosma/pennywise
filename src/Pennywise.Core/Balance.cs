namespace Pennywise.Core;

public sealed record Balance(long AccountId, DateOnly Date, decimal Amount, string UserId, bool FromStatement = false);

public sealed record ReserveStart(DateOnly Date, decimal Amount);
