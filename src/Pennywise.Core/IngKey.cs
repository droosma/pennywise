using System.Security.Cryptography;
using System.Text.Json;

namespace Pennywise.Core;

public sealed record IngKey(string Content, int Nth, int NthWithBalance, decimal? Balance)
{
    private const string Prefix = "ING";

    public string Reference => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{Prefix}:{Content}:{Nth}:{NthWithBalance}:{Balance:0.00}");

    public string SameContentFrom => $"{Prefix}:{Content}:";

    public string SameContentBefore => $"{Prefix}:{Content};";

    public static string Hash(params string[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    public static IngKey? Of(string reference) =>
        reference.Split(':') is [Prefix, var content, var nth, var withBalance, var balance]
            ? new IngKey(content, int.Parse(nth, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(withBalance, System.Globalization.CultureInfo.InvariantCulture),
                balance.Length == 0 ? null : decimal.Parse(balance, System.Globalization.CultureInfo.InvariantCulture))
            : null;

    public bool KnownAmong(IReadOnlyList<IngKey> stored) =>
        Balance is null
            ? stored.Count >= Nth
            : stored.Contains(this)
                || stored.Count(other => other.Balance == Balance) >= NthWithBalance
                || stored.Any(other => other.Balance is null && other.Nth == Nth);
}
