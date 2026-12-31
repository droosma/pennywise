using Pennywise.Core;

namespace Pennywise.Host;

public static class BalanceWords
{
    public const string NotInIt = "interest and other payments are not in it";

    public static IReadOnlyList<string> Statement(Coverage coverage)
    {
        if (coverage.Cover == StatementCover.None)
            return
            [
                "There is no statement of this account for this period. Pennywise counts the transfers that the other " +
                    $"statements show, so {NotInIt}.",
            ];

        List<string> words = [];
        if (coverage is { Short: true, Stated: { } stated })
            words.Add($"The statement of this account does not cover the whole period: it runs from {Dutch.Date(stated.First)} " +
                $"to {Dutch.Date(stated.Last)}. Outside it Pennywise counts the transfers that the other statements show, " +
                $"so {NotInIt}.");
        words.AddRange(coverage.Gaps.Select(gap =>
            $"The statement has no payments from {Dutch.Date(gap.First)} to {Dutch.Date(gap.Last)}. In that time " +
            $"Pennywise counts the transfers that the other statements show, so {NotInIt}."));

        return words;
    }

    public static IReadOnlyList<string> Row(AccountYear year, DateOnly before, DateOnly end)
    {
        var now = year.End!;
        List<string> words = [];
        if (year.Coverage.Stated is { } stated)
        {
            if ((!year.HasYear || stated.First > now.From.Date)
                && stated.First > before.AddDays(ImportGap.QuietDays + 1) && stated.First <= end)
                words.Add($"payments from {Short(stated.First, end)}");
            if (stated.Last < end && stated.Last > before)
                words.Add($"statement until {Short(stated.Last, end)}");
            words.AddRange((year.HasYear ? now.Coverage.Gaps : year.Coverage.Gaps)
                .Where(gap => gap.Last > before && gap.First < end)
                .Select(gap => $"no payments from {Short(gap.First, end)} to {Short(gap.Last, end)}"));
        }

        var unsaid = words.Count == 0 || now.From.Date < before || now.From.Date > end;
        if (year is { HasYear: true, Start: { } start } && start.Coverage.Cover != StatementCover.Whole
            && (start.From.Date != before.AddDays(1) || start.Transfers.Count > 0))
            words.Add($"1 January: {Transfers(start, before, end)}");
        if (unsaid && now.Coverage.Cover != StatementCover.Whole)
            words.Add(Transfers(now, end, end));

        return words;
    }

    private static string Transfers(CountedBalance balance, DateOnly on, DateOnly end)
    {
        var only = balance.Coverage.Cover == StatementCover.None ? "transfers only" : "in part transfers only";
        var from = Short(balance.From.Date, end);

        return balance.From.Date < on ? $"{only} since {from}" : $"{only}, counted back from {from}";
    }

    private static string Short(DateOnly date, DateOnly end) =>
        date.Year == end.Year ? Dutch.Day(date) : Dutch.Date(date);

    public static string Counted(CountedBalance balance, string lead = "Counted")
    {
        var (payments, transfers) = (balance.Payments.Count, balance.Transfers.Count);
        List<string> counted = [];
        if (payments > 0)
            counted.Add($"{payments} {(payments == 1 ? "payment" : "payments")} of the statement");
        if (transfers > 0)
            counted.Add($"{transfers} {(transfers == 1 ? "transfer" : "transfers")} in the other statements");

        var from = $"{lead} from the balance of {Dutch.Date(balance.From.Date)}";
        return counted.Count == 0 ? $"{from}. No payment is counted with it." : $"{from} and {Dutch.Names(counted)}.";
    }
}
