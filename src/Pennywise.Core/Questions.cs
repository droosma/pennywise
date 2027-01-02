using System.Security.Cryptography;
using System.Text.Json;

namespace Pennywise.Core;

public sealed record OpenPayment(long Id, long AccountId, BankTransaction Transaction);

public sealed record Question(IReadOnlyList<OpenPayment> Payments, Rule? Conditions)
{
    public OpenPayment Latest => Payments[0];

    public decimal Total => Payments.Sum(payment => payment.Transaction.Amount);

    public string? Shop { get; init; }

    public int Branches => Payments
        .Select(payment => ShopName.Branch(payment.Transaction.CounterName))
        .Distinct()
        .Count();

    public string Title(Naming naming) => Shop is { } shop
        && Payments.Select(payment => payment.Transaction.CounterName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
        ? ShopName.Shown(
            Payments.Select(payment => payment.Transaction.CounterName).MinBy(name => ShopName.Of(name)?.Length)!, shop)
        : naming.Of(Latest.Transaction).Title;

    public PaymentGroup ForModel(Naming naming) => new(
        Holder(naming),
        Latest.Transaction.Amount > 0,
        Latest.Transaction.Method,
        Payments.Count,
        Payments.Select(payment => payment.Transaction.Amount).ToList(),
        Payments.Select(payment => payment.Transaction.Date.Month).ToList(),
        Payments.Select(payment => BankWords.Words(payment.Transaction)).ToList(),
        Latest.Transaction.CreditorId);

    private string Holder(Naming naming)
    {
        var title = naming.Of(Latest.Transaction).Title;
        return title == Latest.Transaction.CounterAccount ? "Unknown party" : title;
    }
}

public static class Questions
{
    public static IReadOnlyList<Question> Group(IEnumerable<OpenPayment> open, IEnumerable<BankTransaction>? known = null)
    {
        var all = open.ToList();
        var shops = ShopName.Group(all.Select(payment => (payment.Id, payment.Transaction)), known);
        return all
            .GroupBy(payment => shops.TryGetValue(payment.Id, out var shop)
                ? (Alike: ("", "", "", "", payment.Transaction.Amount > 0, 0L), Shop: shop)
                : (Alike: Alike(payment), Shop: (string?)null))
            .SelectMany(party => party.Key.Shop is { } shop
                ? [Asked(party, new Rule(0, null, null, null, null, party.Key.Alike.Item5, new RuleTarget.Outside(""), Shop: shop))]
                : ByAmount(party).Select(group => Asked(group,
                    party.Key.Alike.Item6 == 0 ? Rules.Suggest(group[0].Transaction, new RuleTarget.Outside("")) : null)))
            .OrderByDescending(question => Math.Abs(question.Total))
            .ThenByDescending(question => question.Latest.Transaction.Date)
            .ThenBy(question => question.Latest.Id)
            .ToList();

        static Question Asked(IEnumerable<OpenPayment> payments, Rule? conditions) => new(
            payments.OrderByDescending(payment => payment.Transaction.Date).ThenByDescending(payment => payment.Id).ToList(),
            conditions)
        {
            Shop = conditions?.Shop,
        };
    }

    public static string Key(Question question) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            (question.Shop is { } shop
                ? $"shop:{shop}:{question.Latest.Transaction.Amount > 0}"
                : Alike(question.Latest).ToString()) + (DirectDebit(question.Latest) ? "" : question.Payments[^1].Id))));

    internal static bool AmountsAlike(decimal amount, decimal middle) =>
        Math.Abs(Math.Abs(amount) - Math.Abs(middle)) <= Math.Abs(middle) * 0.25m;

    private static IEnumerable<List<OpenPayment>> ByAmount(IEnumerable<OpenPayment> party)
    {
        var left = party.OrderBy(payment => Math.Abs(payment.Transaction.Amount)).ThenBy(payment => payment.Id).ToList();
        while (left.Count > 0)
        {
            var group = DirectDebit(left[0]) ? left : AroundMiddle(left);
            while (!DirectDebit(group[0]) && AroundMiddle(group) is var closer && closer.Count < group.Count)
            {
                group = closer;
            }

            yield return group;
            left = left.Except(group).ToList();
        }
    }

    private static List<OpenPayment> AroundMiddle(List<OpenPayment> byAmount)
    {
        var middle = byAmount[byAmount.Count / 2].Transaction.Amount;
        return byAmount.Where(payment => AmountsAlike(payment.Transaction.Amount, middle)).ToList();
    }

    private static bool DirectDebit(OpenPayment payment) =>
        !string.IsNullOrWhiteSpace(payment.Transaction.CreditorId) || !string.IsNullOrWhiteSpace(payment.Transaction.Mandate);

    public static IReadOnlyList<PlacedExample> Examples(IReadOnlyList<Payment> payments, Naming naming)
    {
        var byUser = payments
            .Where(payment => payment.Parts.Any(part => part.UserId is not null && part.OtherAccountId is null
                && part.SettlementId is null && part.DepositPerson is null))
            .ToDictionary(payment => payment.Id);
        return Group(
                byUser.Values.Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)),
                payments.Select(payment => payment.Transaction))
            .OrderByDescending(question => question.Latest.Transaction.Date)
            .ThenByDescending(question => question.Latest.Id)
            .Select(question =>
            {
                var lines = byUser[question.Latest.Id].Parts.Select(part => part.LineId).OfType<long>().ToList();
                return new PlacedExample(
                    question.ForModel(naming), lines.Count > 0 ? ProposalKind.Lines : ProposalKind.Outside, lines,
                    question.Latest.Transaction.CounterName);
            })
            .ToList();
    }

    private static (string Counter, string Creditor, string Mandate, string Text, bool MoneyIn, long Alone) Alike(OpenPayment payment)
    {
        var rule = Rules.Suggest(payment.Transaction, new RuleTarget.Outside(""));
        var alone = Rules.Identifies(rule) && !IngCardCsv.IsRepayment(payment.Transaction) ? 0 : payment.Id;
        return (Upper(rule.CounterAccount), Upper(rule.CreditorId), Upper(rule.Mandate), Upper(rule.TextContains),
            rule.MoneyIn == true, alone);
    }

    private static string Upper(string? value) => value?.ToUpperInvariant() ?? "";
}
