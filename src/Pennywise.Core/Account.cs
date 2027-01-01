namespace Pennywise.Core;

public enum AccountKind { Joint, Bills, Pot, Personal, CreditCard }

public sealed record Account(long Id, string Number, string Name, AccountKind Kind, string Owner)
{
    public static string Normalize(string number) =>
        string.Concat(number.Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant();
}
