using System.Globalization;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class PlacementWords(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Account> accounts,
    IReadOnlyList<(string Value, string Label)> owners, Naming naming)
{
    public IReadOnlyList<BudgetLine> Lines { get; } = lines
        .OrderBy(line => line.Owner != BudgetView.Joint)
        .ThenBy(line => line.Owner)
        .ThenBy(line => line.Group)
        .ThenBy(line => line.Name)
        .ThenBy(line => line.Part)
        .ToList();

    public IReadOnlyList<Account> Accounts { get; } = accounts;

    public Naming Naming { get; } = naming;

    public Readable Read(BankTransaction row) => Naming.Of(row);

    public string Line(long lineId)
    {
        var line = Lines.Single(line => line.Id == lineId);
        var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
        var owner = line.Owner == BudgetView.Joint ? "" : $"{AccountForm.Label(owners, line.Owner)} · ";
        return $"{owner}{line.Group} · {name}";
    }

    public BudgetLine Find(long lineId) => Lines.Single(line => line.Id == lineId);

    public string? Person(BudgetLine line) =>
        line.Owner == BudgetView.Joint ? null : AccountForm.Label(owners, line.Owner);

    public string Named(BudgetLine line) =>
        line.Part is null || line.Part == Person(line) ? line.Name : line.Title;

    public string PersonFirst(long lineId)
    {
        var line = Find(lineId);
        var person = Person(line) is { } owner ? $"{owner}: " : "";
        return $"{person}{line.Group} · {Named(line)}";
    }

    public string BelongsPersonFirst(PlacedPart part) => part.LineId is { } line ? PersonFirst(line) : Belongs(part);

    public string WholeLine(IReadOnlyList<long> lineIds)
    {
        var line = Find(lineIds[0]);
        var person = Person(line) is { } owner ? $"{owner}: " : "";
        return $"{person}{line.Group} · {line.Name}, all {lineIds.Count} parts";
    }

    public IReadOnlyList<Account> On(IEnumerable<long> accountIds) => accountIds
        .Distinct()
        .Select(id => Accounts.FirstOrDefault(account => account.Id == id))
        .OfType<Account>()
        .ToList();

    public string Account(long accountId) => Accounts.Single(account => account.Id == accountId).Name;

    public string Belongs(PlacedPart part) =>
        part.Event is { } held ? part.LineId is { } rest ? $"{Line(rest)}, the rest of {held.Name}" : $"Part of {held.Name}"
        : part is { LineId: { } counted, OtherAccountId: { } from } ? $"{Line(counted)}, transfer with {Account(from)}"
        : part.LineId is { } line ? Line(line)
        : part.OtherAccountId is { } account ? $"Transfer, own account {Account(account)}"
        : part.Unknown ? "Unknown, not divided yet"
        : part.DepositPerson is { } person ? $"Deposit of {person} for {Month(part.DepositMonth!.Value)}"
        : part.Reason is null && part.SettlementId is not null ? "Settled, outside the budget"
        : $"Outside the budget: {part.Reason}";

    public string? AboveLines(Payment payment)
    {
        var split = payment.Parts.Select(part => Lines.FirstOrDefault(line => line.Id == part.LineId))
            .OfType<BudgetLine>()
            .ToList();
        if (split.Count < 2 || split.Count != payment.Parts.Count || !split.Any(line => line.ThroughJoint)
            || Split.AboveLines(payment.Transaction.Amount, split, payment.Transaction.Date) is not { } above || above == 0m)
        {
            return null;
        }

        return $"This bill is {Dutch.Euro(Math.Abs(above))} {(above > 0 ? "more" : "less")} than its lines.";
    }

    public static string Month(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public string? Lowered(SavedAnswer saved)
    {
        var parts = saved.Latest.Parts;
        var lines = parts.Select(part => Lines.FirstOrDefault(line => line.Id == part.LineId)).OfType<BudgetLine>().ToList();
        if (saved.Latest.Transaction.Amount <= 0 || lines.Count != parts.Count || !lines.All(line => LineCosts.IsCost(line.Kind)))
            return null;

        if (lines.Count == 1)
            return lines[0].Part is { } part ? $"{lines[0].Name} ({part})" : lines[0].Name;

        return lines.Select(line => line.Name).Distinct().ToList() is [var name] ? name : $"{lines.Count} lines";
    }

    public static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    public string Conditions(Rule rule, BankTransaction? example)
    {
        var conditions = new List<string>();
        var direction = rule.MoneyIn switch { true => "from", false => "to", null => "from or to" };
        var called = Called(rule, example);
        if (rule.CounterAccount is { } counter && called is null)
            conditions.Add($"{direction} account {counter}");
        if (called is not null)
            conditions.Add($"{direction} {called}");
        else if (rule.CreditorId is { } creditor)
            conditions.Add($"with creditor ID {creditor}");
        if (rule.CounterAccount is not null && rule.CreditorId is not null && called is not null)
            conditions.Add("on the same account");
        if (rule.Mandate is not null)
            conditions.Add($"under the same mandate{OfMandate(called, example)}");
        else if (rule.CreditorId is not null && rule.TextContains is null)
            conditions.Add(rule.MoneyIn == true
                ? "for all refunds of direct debits of this company"
                : "for all direct debits of this company");
        if (rule.TextContains is { } text)
        {
            var words = Words(rule, example, text);
            var number = words.Count(char.IsLetterOrDigit) < text.Count(char.IsLetterOrDigit) ? " and a number" : "";
            var only = rule.Exact ? "exactly " : "";
            var where = rule.Exact ? "as the name or description" : "in the name or description";
            conditions.Add(words.Length > 0
                ? $"with {only}‘{words}’{number} {where}"
                : "with the same text in the name or description");
        }

        if (rule.Shop is { } shop)
            conditions.Add($"{direction} the shop ‘{ShopName.Titled(shop)}’, each branch of it");

        if (rule.Amounts is { } range)
            conditions.Add($"from {Dutch.Euro(range.Lowest)} up to and including {Dutch.Euro(range.Highest)}");

        var money = rule.MoneyIn switch
        {
            true => "money you receive",
            false => "money you pay",
            null => "money you pay or receive",
        };

        return $"{money} {string.Join(", ", conditions)}";
    }

    public string Who(Rule rule, BankTransaction? example)
    {
        if (Called(rule, example) is { } called)
            return called;

        if (rule.TextContains is { } text && Words(rule, example, text) is { Length: > 0 } words)
            return $"‘{words}’";

        if (rule.Shop is { } shop)
            return $"‘{ShopName.Titled(shop)}’";

        return rule.CounterAccount ?? rule.CreditorId ?? "A payment";
    }

    private static string Words(Rule rule, BankTransaction? example, string text) =>
        BankWords.WithoutCodes(text, [rule.Mandate, rule.CreditorId, .. example is null ? [] : BankWords.Codes(example)]);

    public string Goes(RuleTarget? target) => target switch
    {
        RuleTarget.Lines { Ids.Count: 1 } one => $"goes to {Line(one.Ids[0])}",
        RuleTarget.Lines many =>
            $"is divided over {Listed(many.Ids.Select(Line).ToList())}, by the budgeted amounts",
        RuleTarget.Transfer transfer => $"counts as a transfer between own accounts ({Account(transfer.AccountId)})",
        RuleTarget.Outside outside => $"is outside the budget ({outside.Reason})",
        RuleTarget.Deposit deposit => $"is a deposit of {deposit.Person}",
        RuleTarget.Bill => "is divided by what is in the bill",
        _ => "goes to what you choose here. With more lines, Pennywise divides by the budgeted amounts",
    };

    private static string OfMandate(string? called, BankTransaction? example)
    {
        if (example is null)
            return "";

        var words = BankWords.Cut(BankWords.WordsWithoutDue(example), BankWords.LongestTitle);
        return words.Length > 0 && !words.Equals(called, StringComparison.OrdinalIgnoreCase) ? $" as ‘{words}’" : "";
    }

    private string? Called(Rule rule, BankTransaction? example)
    {
        if (example is null)
            return null;

        if (rule.CreditorId is null)
            return rule.CounterAccount is null ? null : Naming.Parties.Of(example with { CreditorId = null })?.Name;

        if (rule.Mandate is null)
            return Naming.Parties.Of(example)?.Name ?? BankWords.CompanyName(example, Naming.Household);

        var title = Read(example).Title;
        return title.Contains(rule.CreditorId, StringComparison.OrdinalIgnoreCase) ? null : title;
    }

    private static string Listed(List<string> names) => $"{string.Join(", ", names[..^1])} and {names[^1]}";
}
