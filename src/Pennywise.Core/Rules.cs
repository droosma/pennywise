using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record Rule(long Id, string? CounterAccount, string? CreditorId, string? Mandate, string? TextContains, bool? MoneyIn, RuleTarget Target,
    AmountRange? Amounts = null, string? Shop = null);

public sealed record AmountRange(decimal Lowest, decimal Highest);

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

    public sealed record Deposit(string Person) : RuleTarget;

    public sealed record Bill(string PartyKey) : RuleTarget;
}

public static partial class Rules
{
    public static RuleTarget? Match(BankTransaction transaction, IReadOnlyList<Account> own, IReadOnlyList<Rule> rules) =>
        Find(transaction, own, rules)?.Target;

    public static (Placement Placement, long? RuleId)? Place(
        BankTransaction transaction, IReadOnlyList<Account> own, IReadOnlyList<Rule> rules, IReadOnlyList<BudgetLine> lines,
        IReadOnlyList<BillParts>? bills = null, HouseholdMonths? months = null)
    {
        if (Find(transaction, own, rules) is not var (target, ruleId))
        {
            return null;
        }

        switch (target)
        {
            case RuleTarget.Transfer transfer:
                return (new Placement.Transfer(transfer.AccountId), ruleId);
            case RuleTarget.Outside outside:
                return (new Placement.Outside(outside.Reason), ruleId);
            case RuleTarget.Deposit deposit:
                return (new Placement.Deposit(deposit.Person, DepositMatch.MonthOf(transaction.Date, transaction.Description, months)), ruleId);
            case RuleTarget.Bill bill:
                return Bills.For(bill.PartyKey, transaction.Date, bills ?? []) is { } known
                    && Running(known.Parts.Select(part => part.LineId).ToList(), lines, transaction.Date) is not null
                    ? (Bills.Place(transaction.Amount, known), ruleId)
                    : null;
            case RuleTarget.Lines named:
                return Running(named.Ids, lines, transaction.Date) is { } chosen
                    ? (new Placement.OnLines(Split.ByBudget(transaction.Amount, chosen, transaction.Date)), ruleId)
                    : null;
            default:
                throw new ArgumentOutOfRangeException(nameof(rules));
        }
    }

    public static List<BudgetLine>? Running(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> lines, DateOnly date)
    {
        var chosen = lines.Where(line => ids.Contains(line.Id)).ToList();
        return chosen.Count == 0 || chosen.Any(line => date >= line.StoppedFrom) ? null : chosen;
    }

    private static (RuleTarget Target, long? RuleId)? Find(
        BankTransaction transaction, IReadOnlyList<Account> own, IReadOnlyList<Rule> rules)
    {
        var counter = AccountNumber(transaction.CounterAccount);
        var paidFrom = AccountNumber(transaction.Account);
        if (counter.Length > 0 && !Same(counter, paidFrom)
            && own.FirstOrDefault(account => Same(AccountNumber(account.Number), counter)) is { } other
            && !MayBeDeposit(transaction, own.FirstOrDefault(account => Same(AccountNumber(account.Number), paidFrom)), other))
        {
            return (new RuleTarget.Transfer(other.Id), null);
        }

        var self = own.FirstOrDefault(account => Same(AccountNumber(account.Number), paidFrom));
        var best = Best(transaction);
        if (best is null && IngCardCsv.Kind(transaction) == CardRow.Refund)
            best = Best(transaction with { Amount = -transaction.Amount });
        if (best is null)
        {
            return null;
        }

        var targets = best.Select(rule => rule.Target).Distinct().ToList();
        return targets.Count == 1 ? (targets[0], best.Min(rule => rule.Id)) : null;

        IGrouping<(int, bool, int), Rule>? Best(BankTransaction asked) => rules
            .Where(rule => Fits(rule, asked) && Possible(rule.Target, self, asked))
            .GroupBy(rule => (Fields(rule), rule.Shop is null, rule.Shop?.Length ?? 0))
            .MaxBy(group => group.Key);
    }

    private static bool MayBeDeposit(BankTransaction transaction, Account? self, Account other) =>
        transaction.Amount > 0 && self?.Kind == AccountKind.Joint && DepositFind.OfPerson(other);

    private static bool Possible(RuleTarget target, Account? self, BankTransaction transaction) => target switch
    {
        RuleTarget.Transfer transfer => transfer.AccountId != self?.Id,
        RuleTarget.Deposit => self?.Kind == AccountKind.Joint && transaction.Amount > 0,
        RuleTarget.Bill => transaction.Amount < 0,
        _ => true,
    };

    public static Rule Suggest(BankTransaction transaction, RuleTarget target)
    {
        var counter = Optional(AccountNumber(transaction.CounterAccount));
        var creditor = Optional(transaction.CreditorId);
        var mandate = Optional(transaction.Mandate);
        var shop = ShopName.Of(transaction);
        var text = counter is null && creditor is null && mandate is null && shop is null
            ? Optional(Stable(transaction.CounterName)) ?? Optional(Stable(transaction.Description))
            : null;
        return new Rule(0, counter, creditor, mandate, text, transaction.Amount > 0, target, Shop: shop);
    }

    public static bool Identifies(Rule rule) => Identifiers(rule) > 0;

    public static bool SameConditions(Rule one, Rule other) =>
        one.MoneyIn == other.MoneyIn
        && Same(AccountNumber(one.CounterAccount ?? ""), AccountNumber(other.CounterAccount ?? ""))
        && Same(one.CreditorId ?? "", other.CreditorId)
        && Same(one.Mandate ?? "", other.Mandate)
        && Same(one.TextContains ?? "", other.TextContains ?? "")
        && one.Shop == other.Shop
        && one.Amounts == other.Amounts;

    public static bool Replaces(Rule made, Rule old, IEnumerable<BankTransaction> answered) =>
        SameConditions(made, old)
        || (made.Shop is { } shop && ShopOf(old) is { } earlier && ShopName.Covers(shop, earlier)
            && SameConditions(made, old with { TextContains = old.Shop is null ? null : old.TextContains, Shop = shop })
            && answered.Any(payment => Fits(old, payment)));

    private static string? ShopOf(Rule rule) => rule.Shop ?? (rule.TextContains is { } words ? ShopName.Of(words) : null);

    private static bool Fits(Rule rule, BankTransaction transaction) =>
        Identifiers(rule) > 0
        && (rule.MoneyIn is not { } moneyIn || moneyIn == transaction.Amount > 0)
        && (rule.Amounts is not { } range
            || (Math.Abs(transaction.Amount) >= range.Lowest && Math.Abs(transaction.Amount) <= range.Highest))
        && (Optional(rule.CounterAccount) is not { } counter
            || Same(AccountNumber(counter), AccountNumber(transaction.CounterAccount)))
        && (Optional(rule.CreditorId) is not { } creditor || Same(creditor, transaction.CreditorId))
        && (Optional(rule.Mandate) is not { } mandate || Same(mandate, transaction.Mandate))
        && (Optional(rule.TextContains) is not { } text || Contains(transaction, Stable(text)))
        && (rule.Shop is not { } shop || (ShopName.Of(transaction) is { } name && ShopName.Covers(shop, name)));

    private static bool Contains(BankTransaction transaction, string text) =>
        text.Length > 0
        && (Stable(transaction.CounterName).Contains(text, StringComparison.OrdinalIgnoreCase)
            || Stable(transaction.Description).Contains(text, StringComparison.OrdinalIgnoreCase));

    private static int Identifiers(Rule rule) =>
        new[] { rule.CounterAccount, rule.CreditorId, rule.Mandate, rule.TextContains, rule.Shop }.Count(field => Optional(field) is not null);

    private static int Fields(Rule rule) => Identifiers(rule) + (rule.MoneyIn is null ? 0 : 1) + (rule.Amounts is null ? 0 : 1);

    private static bool Same(string one, string? other) => string.Equals(one, other ?? "", StringComparison.OrdinalIgnoreCase);

    private static string AccountNumber(string number) => number.Replace(" ", "");

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Stable(string text) => Spaces().Replace(LongNumber().Replace(text, " "), " ").Trim();

    [GeneratedRegex("[0-9]{4,}")]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
