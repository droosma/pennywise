using Pennywise.Core;

namespace Pennywise.Host;

public static class AccountWords
{
    public static string Lines(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> lines) =>
        And(lines.Where(line => ids.Contains(line.Id)).Select(line => line.Title).ToList());

    public static string And(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Join("", names) : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    public static string Transfers(int count) => count == 1 ? "1 transfer" : $"{count} transfers";

    public static string Counts(IReadOnlyList<Payment> counting, string lines, bool saved)
    {
        var into = counting.Where(payment => payment.Transaction.Amount < 0).ToList();
        var back = counting.Where(payment => payment.Transaction.Amount > 0).ToList();
        var verb = saved ? (into.Count == 1 ? "counts" : "count") : "will count";
        var text = $"{Transfers(into.Count)}, together {Dutch.Euro(-into.Sum(payment => payment.Transaction.Amount))}, " +
            $"{verb} on {lines}.";
        if (back.Count > 0)
            text += $" {Transfers(back.Count)} back, {Dutch.Euro(back.Sum(payment => payment.Transaction.Amount))}, " +
                (saved ? (back.Count == 1 ? "lowers it." : "lower it.") : "will lower it.");

        return text;
    }

    public static string? OwnStatement(string account, DateOnly? from) => from is { } date
        ? $"{account} has its own statement from {Dutch.Date(date)}. From that day the payments in it count, " +
            "and its transfers are ordinary transfers again."
        : null;
}
