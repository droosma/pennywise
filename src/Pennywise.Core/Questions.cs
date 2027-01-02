using System.Security.Cryptography;
using System.Text.Json;

namespace Pennywise.Core;

public sealed record OpenPayment(long Id, long AccountId, BankTransaction Transaction);

public sealed record Question(IReadOnlyList<OpenPayment> Payments, Rule? Conditions)
{
    public OpenPayment Latest => Payments[0];

    public decimal Total => Payments.Sum(payment => payment.Transaction.Amount);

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
    public static IReadOnlyList<Question> Group(IEnumerable<OpenPayment> payments, IReadOnlyList<OpenPayment> open)
    {
        var grouped = payments.ToList();
        var others = new Rules.Candidates(open.Union(grouped).ToList());
        var keys = new Dictionary<OpenPayment, (string, string, string, string, bool, long)>();

        (string, string, string, string, bool, long) Of(OpenPayment payment) =>
            keys.TryGetValue(payment, out var key) ? key : keys[payment] = Alike(payment);

        return grouped.GroupBy(Of)
            .SelectMany(party => ByAmount(party).Select(group =>
            {
                var members = group.OrderByDescending(payment => payment.Transaction.Date)
                    .ThenByDescending(payment => payment.Id).ToList();
                var rule = party.Key.Item6 == 0 ? Offered(members) : null;
                if (rule is not null && others.MayFit(rule).Any(other =>
                        Rules.Fits(rule, other.Transaction) && !Of(other).Equals(party.Key)))
                {
                    rule = null;
                }

                return new Question(members, rule);
            }))
            .OrderByDescending(question => Math.Abs(question.Total))
            .ThenByDescending(question => question.Latest.Transaction.Date)
            .ThenBy(question => question.Latest.Id)
            .ToList();
    }

    internal static IReadOnlyList<Question> Group(IEnumerable<OpenPayment> open)
    {
        var all = open.ToList();
        return Group(all, all);
    }

    private static Rule? Offered(List<OpenPayment> payments)
    {
        var latest = payments[0].Transaction;
        if (PaymentRequests.Of(latest) is not null)
            return null;

        var rule = Rules.Suggest(latest, new RuleTarget.Outside(""));
        if (!KeptApartByWords(payments[0]) || BankWords.RuleWords(latest) is not { Length: > 0 } words)
            return rule;

        if (rule.TextContains is not null)
            return null;

        var narrowed = rule with { TextContains = words };
        return payments.All(payment => Rules.Fits(narrowed, payment.Transaction)) ? narrowed : null;
    }

    public static string Key(Question question) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            Alike(question.Latest).ToString() + (DirectDebit(question.Latest) ? "" : question.Payments[^1].Id))));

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
        return Group(byUser.Values.Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)))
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
        var asked = PaymentRequests.Of(payment.Transaction) is { } request ? $"|{request.Person}"
            : KeptApartByWords(payment) ? $"|{BankWords.Said(payment.Transaction)}"
            : "";
        return (Upper(rule.CounterAccount), Upper(rule.CreditorId), Upper(rule.Mandate), Upper(rule.TextContains + asked),
            rule.MoneyIn == true, alone);
    }

    private static bool KeptApartByWords(OpenPayment payment) =>
        BankWords.IsBank(payment.Transaction.CounterName)
        || (DirectDebit(payment) && BankWords.IsPersonName(payment.Transaction.CounterName));

    private static string Upper(string? value) => value?.ToUpperInvariant() ?? "";
}
