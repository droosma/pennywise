namespace Pennywise.Core;

internal static class Apportion
{
    public static IReadOnlyList<decimal> InCents(decimal amount, IReadOnlyList<decimal> weights)
    {
        var total = weights.Sum();
        var cents = Math.Round(amount * 100, MidpointRounding.AwayFromZero);
        var exact = weights.Select(weight => cents * weight / total).ToList();
        var parts = exact.Select(Math.Floor).ToArray();
        var leftover = (int)(cents - parts.Sum());

        foreach (var index in Enumerable.Range(0, parts.Length)
            .OrderByDescending(index => exact[index] - parts[index])
            .ThenByDescending(index => index)
            .Take(leftover))
        {
            parts[index]++;
        }

        return parts.Select(part => part / 100).ToList();
    }
}
