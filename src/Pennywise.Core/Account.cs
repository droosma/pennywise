namespace Pennywise.Core;

public enum AccountKind { Joint, Bills, Pot, Personal }

public sealed record Account(long Id, string Number, string Name, AccountKind Kind, string Owner);
