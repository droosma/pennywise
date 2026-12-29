namespace Pennywise.Core;

public sealed record OpenPayment(long Id, long AccountId, BankTransaction Transaction);

public sealed record Question(IReadOnlyList<OpenPayment> Payments, Rule? Conditions)
{
    public OpenPayment Latest => Payments[0];

    public decimal Total => Payments.Sum(payment => payment.Transaction.Amount);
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

    private static (string Counter, string Creditor, string Mandate, string Text, bool MoneyIn, long Alone) Alike(OpenPayment payment)
    {
        var rule = Rules.Suggest(payment.Transaction, new RuleTarget.Outside(""));
        var alone = Rules.Identifies(rule) ? 0 : payment.Id;
        return (Key(rule.CounterAccount), Key(rule.CreditorId), Key(rule.Mandate), Key(rule.TextContains),
            rule.MoneyIn == true, alone);
    }

    private static string Key(string? value) => value?.ToUpperInvariant() ?? "";
}
