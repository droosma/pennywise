using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class PlacementWords(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Account> accounts,
    IReadOnlyList<(string Value, string Label)> owners)
{
    public IReadOnlyList<BudgetLine> Lines { get; } = lines
        .OrderBy(line => line.Owner != BudgetView.Joint)
        .ThenBy(line => line.Owner)
        .ThenBy(line => line.Group)
        .ThenBy(line => line.Name)
        .ThenBy(line => line.Part)
        .ToList();

    public IReadOnlyList<Account> Accounts { get; } = accounts;

    public static string Who(BankTransaction row) =>
        row.CounterName.Length > 0 ? row.CounterName
        : row.CounterAccount.Length > 0 ? row.CounterAccount
        : row.Description.Length > 0 ? row.Description
        : "Onbekende partij";

    public string Line(long lineId)
    {
        var line = Lines.Single(line => line.Id == lineId);
        var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
        var owner = line.Owner == BudgetView.Joint ? "" : $" · {AccountForm.Label(owners, line.Owner)}";
        return $"{line.Group} · {name}{owner}";
    }

    public string Account(long accountId) => Accounts.Single(account => account.Id == accountId).Name;

    public string Belongs(PlacedPart part) =>
        part.LineId is { } line ? Line(line)
        : part.OtherAccountId is { } account ? $"Overboeking, eigen rekening {Account(account)}"
        : $"Buiten het budget: {part.Reason}";

    public static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    public static string Conditions(Rule rule)
    {
        var conditions = new List<string>();
        if (rule.CounterAccount is { } counter)
            conditions.Add($"{rule.MoneyIn switch { true => "van", false => "aan", null => "van of aan" }} rekening {counter}");
        if (rule.CreditorId is { } creditor)
            conditions.Add($"met incassant-ID {creditor}");
        if (rule.Mandate is { } mandate)
            conditions.Add($"met machtiging {mandate}");
        if (rule.TextContains is { } text)
            conditions.Add($"met ‘{text}’ in de naam of omschrijving");

        var money = rule.MoneyIn switch
        {
            true => "geld dat je ontvangt",
            false => "geld dat je betaalt",
            null => "geld dat je betaalt of ontvangt",
        };

        return $"{money} {string.Join(", ", conditions)}";
    }

    public string Goes(RuleTarget? target) => target switch
    {
        RuleTarget.Lines { Ids.Count: 1 } one => $"gaat naar {Line(one.Ids[0])}",
        RuleTarget.Lines many =>
            $"wordt verdeeld over {Listed(many.Ids.Select(Line).ToList())}, naar de gebudgetteerde bedragen",
        RuleTarget.Transfer transfer => $"telt als overboeking tussen eigen rekeningen ({Account(transfer.AccountId)})",
        RuleTarget.Outside outside => $"valt buiten het budget ({outside.Reason})",
        _ => "gaat naar wat je hier kiest. Bij meer posten verdeelt Pennywise naar de gebudgetteerde bedragen",
    };

    private static string Listed(List<string> names) => $"{string.Join(", ", names[..^1])} en {names[^1]}";
}
