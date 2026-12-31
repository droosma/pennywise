using Pennywise.Core;

namespace Pennywise.Host;

public sealed record DepositRow(string Name, decimal? Now, decimal Next)
{
    public decimal? Difference => Next - Now;
}

public sealed record DepositNews(
    DateOnly Month, DateOnly Before, IReadOnlyList<DepositRow> Rows, IReadOnlyList<DepositReason> Reasons,
    decimal Together)
{
    public bool Up => Rows.Any(row => row.Difference > 0);

    public bool Down => Rows.Any(row => row.Difference < 0);

    public string Line => $"The deposit {(Up == Down ? "changes" : Up ? "goes up" : "goes down")} from 1 {Dutch.Month(Month.Month)}";

    public string Column => Up == Down ? "Difference" : Up ? "More" : "Less";

    public bool Summed => Reasons.Any(reason => reason.PerMonth is not null);

    public RowSum Rounding => new(
        Reasons.Sum(reason => reason.LineIds.Count),
        [Together - Reasons.Sum(reason => reason.PerMonth ?? 0m)]);

    public static string Name(DepositReason reason) => string.Join(", ",
        new[] { reason.Change == DepositChange.Income ? "Income" : reason.Name, Dutch.Names(reason.Persons) }
            .Where(part => part.Length > 0));

    public string? Word(DepositReason reason) => reason switch
    {
        { OnlyThisMonth: true } => $"only in {Dutch.Month(Month.Month)}",
        { Change: DepositChange.New } => "new",
        { Change: DepositChange.Stops } => "stops",
        { Change: DepositChange.Full } => "full",
        { Change: DepositChange.WasUsed } => "was used",
        _ => null,
    };

    public static DepositNews Of(DepositOutlook outlook)
    {
        var (now, next) = outlook;
        IReadOnlyList<DepositRow> rows = next.Shares.Count == 0
            ? [new DepositRow("Total", now.ToDeposit, next.ToDeposit)]
            : next.Shares.Select(share => share.Owner)
                .Concat(now.Own.Concat(next.Own).Select(costs => costs.Owner))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select(person => new DepositRow(
                    person, now.Shares.Count == 0 ? null : now.Should(person), next.Should(person)))
                .ToList();
        return new DepositNews(next.Month, now.Month, rows, next.Reasons, next.ToDeposit - now.ToDeposit);
    }
}
