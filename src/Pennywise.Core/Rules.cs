using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record Rule(long Id, string? CounterAccount, string? CreditorId, string? Mandate, string? TextContains, bool? MoneyIn, RuleTarget Target);

public abstract record RuleTarget
{
    private RuleTarget()
    {
    }

    public sealed record Lines(IReadOnlyList<long> Ids) : RuleTarget
    {
        public bool Equals(Lines? other) => other is not null && Ids.ToHashSet().SetEquals(other.Ids);

        public override int GetHashCode() => Ids.Distinct().Aggregate(0, (hash, id) => hash ^ id.GetHashCode());
    }

    public sealed record Transfer(long AccountId) : RuleTarget;

    public sealed record Outside(string Reason) : RuleTarget;
}

public static partial class Rules
{
    public static RuleTarget? Match(BankTransaction transaction, IReadOnlyList<Account> own, IReadOnlyList<Rule> rules)
    {
        var counter = AccountNumber(transaction.CounterAccount);
        var paidFrom = AccountNumber(transaction.Account);
        if (counter.Length > 0 && !Same(counter, paidFrom)
            && own.FirstOrDefault(account => Same(AccountNumber(account.Number), counter)) is { } other)
        {
            return new RuleTarget.Transfer(other.Id);
        }

        var self = own.FirstOrDefault(account => Same(AccountNumber(account.Number), paidFrom))?.Id;
        var best = rules
            .Where(rule => Fits(rule, transaction) && !(rule.Target is RuleTarget.Transfer transfer && transfer.AccountId == self))
            .GroupBy(Fields)
            .MaxBy(group => group.Key);
        if (best is null)
        {
            return null;
        }

        var targets = best.Select(rule => rule.Target).Distinct().ToList();
        return targets.Count == 1 ? targets[0] : null;
    }

    public static Rule Suggest(BankTransaction transaction, RuleTarget target)
    {
        var counter = Optional(AccountNumber(transaction.CounterAccount));
        var creditor = Optional(transaction.CreditorId);
        var mandate = Optional(transaction.Mandate);
        var text = counter is null && creditor is null && mandate is null
            ? Optional(Stable(transaction.CounterName)) ?? Optional(Stable(transaction.Description))
            : null;
        return new Rule(0, counter, creditor, mandate, text, transaction.Amount > 0, target);
    }

    private static bool Fits(Rule rule, BankTransaction transaction) =>
        Identifiers(rule) > 0
        && (rule.MoneyIn is not { } moneyIn || moneyIn == transaction.Amount > 0)
        && (Optional(rule.CounterAccount) is not { } counter
            || Same(AccountNumber(counter), AccountNumber(transaction.CounterAccount)))
        && (Optional(rule.CreditorId) is not { } creditor || Same(creditor, transaction.CreditorId))
        && (Optional(rule.Mandate) is not { } mandate || Same(mandate, transaction.Mandate))
        && (Optional(rule.TextContains) is not { } text || Contains(transaction, Stable(text)));

    private static bool Contains(BankTransaction transaction, string text) =>
        text.Length > 0
        && (Stable(transaction.CounterName).Contains(text, StringComparison.OrdinalIgnoreCase)
            || Stable(transaction.Description).Contains(text, StringComparison.OrdinalIgnoreCase));

    private static int Identifiers(Rule rule) =>
        new[] { rule.CounterAccount, rule.CreditorId, rule.Mandate, rule.TextContains }.Count(field => Optional(field) is not null);

    private static int Fields(Rule rule) => Identifiers(rule) + (rule.MoneyIn is null ? 0 : 1);

    private static bool Same(string one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private static string AccountNumber(string number) => number.Replace(" ", "");

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Stable(string text) => Spaces().Replace(LongNumber().Replace(text, " "), " ").Trim();

    [GeneratedRegex("[0-9]{4,}")]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
