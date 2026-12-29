namespace Pennywise.Core;

public sealed record Income(string Owner, decimal Amount, DateOnly? From);
