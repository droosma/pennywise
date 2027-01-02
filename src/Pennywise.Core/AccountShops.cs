namespace Pennywise.Core;

public sealed record Shop(IReadOnlyList<Payment> Payments)
{
    public Payment Latest => Payments[0];

    public decimal Total => Payments.Sum(payment => payment.Transaction.Amount);
}

public static class AccountShops
{
    public static IReadOnlyList<Shop> Of(IReadOnlyList<Payment> open) =>
        open
            .GroupBy(Key)
            .Select(shop => new Shop(shop
                .OrderByDescending(payment => payment.Transaction.Date)
                .ThenByDescending(payment => payment.Id)
                .ToList()))
            .OrderByDescending(shop => Math.Abs(shop.Total))
            .ThenBy(shop => shop.Latest.Id)
            .ToList();

    public static IReadOnlyList<Payment> Same(Payment one, IReadOnlyList<Payment> open) =>
        open.Where(payment => Key(payment) == Key(one)).ToList();

    public static Rule? RuleFor(Shop shop, RuleTarget target)
    {
        var rule = Rules.Suggest(shop.Latest.Transaction, target) with { MoneyIn = null };
        return Rules.Identifies(rule) ? rule : null;
    }

    private static (string, string, string, string, long) Key(Payment payment)
    {
        var rule = Rules.Suggest(payment.Transaction, new RuleTarget.Outside(""));
        return (Upper(rule.CounterAccount), Upper(rule.CreditorId), Upper(rule.Mandate), Upper(rule.TextContains ?? rule.Shop),
            Rules.Identifies(rule) ? 0 : payment.Id);
    }

    private static string Upper(string? value) => value?.ToUpperInvariant() ?? "";
}
