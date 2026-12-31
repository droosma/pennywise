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
    public static IReadOnlyList<Question> Group(IEnumerable<OpenPayment> open) =>
        open
            .GroupBy(Alike)
            .Select(group => new Question(
                group.OrderByDescending(payment => payment.Transaction.Date).ThenByDescending(payment => payment.Id).ToList(),
                group.Key.Alone == 0 ? Rules.Suggest(group.First().Transaction, new RuleTarget.Outside("")) : null))
            .OrderByDescending(question => Math.Abs(question.Total))
            .ThenByDescending(question => question.Latest.Transaction.Date)
            .ThenBy(question => question.Latest.Id)
            .ToList();

    public static string Key(Question question) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            Alike(question.Latest).ToString())));

    public static IReadOnlyList<PlacedExample> Examples(IReadOnlyList<Payment> payments, Naming naming)
    {
        var byUser = payments
            .Where(payment => payment.Parts.Any(part => part.UserId is not null && part.OtherAccountId is null
                && part.SettlementId is null))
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
        var alone = Rules.Identifies(rule) ? 0 : payment.Id;
        return (Upper(rule.CounterAccount), Upper(rule.CreditorId), Upper(rule.Mandate), Upper(rule.TextContains),
            rule.MoneyIn == true, alone);
    }

    private static string Upper(string? value) => value?.ToUpperInvariant() ?? "";
}
