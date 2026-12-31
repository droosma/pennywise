using Pennywise.Core;

namespace Pennywise.Host;

public static class AccountWords
{
    public static string Lines(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> lines) =>
        And(lines.Where(line => ids.Contains(line.Id)).Select(line => Title(line, lines)).ToList());

    private static string Title(BudgetLine line, IReadOnlyList<BudgetLine> lines) =>
        lines.Any(other => other.Owner == line.Owner && other.Title == line.Title && other.Group != line.Group)
            ? $"{line.Title} ({line.Group})"
            : line.Title;

    public static string And(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Join("", names) : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    public static (string Text, NoticeRows? Rows) Short(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> lines)
    {
        var names = lines.Where(line => ids.Contains(line.Id)).OrderBy(line => line.Id).Select(line => Title(line, lines)).ToList();
        if (names.Count < 3)
            return (And(names), null);

        var count = BudgetForms.Count(names.Count, "budget line");
        return (count, new NoticeRows(names.Select(name => new NoticeRow(name, [])).ToList(), count));
    }

    public static string OwnPayments(string account, string lines) =>
        $"{account} is for {lines}. Its own payments count, not the transfers to it.";

    public static string Transfers(int count) => count == 1 ? "1 transfer" : $"{count} transfers";

    public static IReadOnlyList<string> Counts(IReadOnlyList<Payment> counted, long accountId, string lines, bool saved)
    {
        var onLines = counted
            .Select(payment => payment.Parts
                .Where(part => part.OtherAccountId == accountId && part.LineId is not null)
                .Sum(part => part.Amount))
            .ToList();
        var into = counted.Where(payment => payment.Transaction.Amount < 0).ToList();
        var back = onLines.Where(amount => amount > 0).ToList();
        var verb = saved ? (into.Count == 1 ? "counts" : "count") : "will count";
        List<string> text =
        [
            $"{Transfers(into.Count)}, together {Dutch.Euro(-onLines.Where(amount => amount < 0).Sum())}, {verb} on {lines}.",
        ];
        if (back.Count > 0)
            text.Add($"{Transfers(back.Count)} back, {Dutch.Euro(back.Sum())}, " +
                (saved ? (back.Count == 1 ? "lowers it." : "lower it.") : "will lower it."));

        return text;
    }

    public static string OnlySaving(string account, string? linesBefore, int openAgain)
    {
        if (linesBefore is null)
            return "Nothing changes in the budget.";

        var text = $"Its transfers no longer count on {linesBefore}.";
        if (openAgain > 0)
            text += $" {Pages.Transactions.OwnAccountsModel.Count(openAgain, "payment")} of {account} " +
                (openAgain == 1 ? "is open again." : "are open again.");

        return text;
    }

    public static string? OwnStatement(string account, DateOnly? from) => from is { } date
        ? $"{account} has its own statement from {Dutch.Date(date)}. From that day the payments in it count, " +
            "and its transfers are ordinary transfers again."
        : null;
}
