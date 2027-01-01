using Pennywise.Core;

namespace Pennywise.Host;

public static class PlacedNow
{
    public static List<string> Say(
        IEnumerable<Payment> payments, IReadOnlyList<Account> accounts, IReadOnlyList<BudgetLine> lines)
    {
        var cards = accounts.Where(account => account.Kind == AccountKind.CreditCard)
            .Select(account => account.Id).ToHashSet();
        return payments
            .GroupBy(payment => (
                Repayment: cards.Contains(payment.AccountId) && IngCardCsv.IsRepayment(payment.Transaction),
                Is: What(payment.Parts),
                Ruled: payment.Parts.Any(part => part.RuleId is not null)))
            .OrderBy(group => group.Key.Is.Rank)
            .ThenByDescending(group => group.Key.Ruled)
            .ThenBy(group => group.Key.Repayment)
            .Select(group =>
            {
                var count = group.Count();
                var named = (group.Key.Repayment, count) switch
                {
                    (false, 1) => "1 payment",
                    (false, _) => $"{count} payments",
                    (true, 1) => "1 repayment of the card",
                    _ => $"{count} repayments of the card",
                };
                var how = group.Key.Ruled ? ", placed by your rules" : "";
                return $"{named} {(count == 1 ? group.Key.Is.One : group.Key.Is.More)}{how}";
            })
            .ToList();

        (int Rank, string One, string More) What(IReadOnlyList<PlacedPart> parts)
        {
            if (parts.Count == 0)
                return (0, "is a question again", "are questions again");
            if (parts is [{ OtherAccountId: { } other }])
            {
                var to = cards.Contains(other) ? "the card" : accounts.Single(account => account.Id == other).Name;
                return (1, $"is a transfer to {to}", $"are transfers to {to}");
            }

            if (parts is [{ DepositPerson: { } person }])
                return (2, $"is a monthly deposit of {person}", $"are monthly deposits of {person}");

            var ids = parts.Select(part => part.LineId).OfType<long>().ToList();
            var where = ids.Count > 0 ? $"on {AccountWords.Lines(ids, lines)}"
                : parts[0].Reason is not null ? "not in the budget"
                : "settled with other payments";
            return (3, $"is {where}", $"are {where}");
        }
    }

    public static IReadOnlyList<Payment> Changed(IReadOnlyList<Payment> before, IReadOnlyList<Payment> after)
    {
        var old = before.ToDictionary(payment => payment.Id, payment => payment.Parts);
        return after.Where(payment => old.TryGetValue(payment.Id, out var parts) && !parts.SequenceEqual(payment.Parts)).ToList();
    }
}
