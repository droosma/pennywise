using Pennywise.Core;
using Pennywise.Host.Pages.Budget;

namespace Pennywise.Host;

public sealed record DepositRow(string Name, decimal? Now, decimal Next)
{
    public decimal? Difference => Next - Now;
}

public sealed record DepositNews(
    DateOnly Month, DateOnly Before, DateOnly Starts, IReadOnlyList<DepositRow> Rows, IReadOnlyList<DepositReason> Reasons,
    decimal Together, int RoundedParts)
{
    public HouseholdMonths Household { get; init; } = HouseholdMonths.Calendar;

    public bool Up => Rows.Any(row => row.Difference > 0);

    public bool Down => Rows.Any(row => row.Difference < 0);

    public string Line => $"The deposit {(Up == Down ? "changes" : Up ? "goes up" : "goes down")} from {Dutch.Day(Starts)}";

    public string Column => Up == Down ? "Difference" : Up ? "More" : "Less";

    public bool Summed => Reasons.Any(reason => reason.PerMonth is not null);

    public RowSum Rounding => new(
        RoundedParts,
        [Together - Reasons.Sum(reason => reason.PerMonth ?? 0m)]);

    public static string Subject(DepositReason reason) =>
        reason.Change == DepositChange.Income ? "Income" : reason.Name;

    public static bool LinksPersons(DepositReason reason) => reason.Parts is null && reason.LineIds.Count > 1;

    public static IReadOnlyList<string> PartNames(DepositParts parts) =>
        parts.Budgets.Count > 1 ? [] : parts.Names.Count > 2 ? [$"{parts.Names.Count} parts"] : parts.Names;

    public string BudgetOf(DepositReason reason, DepositBudget budget)
    {
        var address = LineModel.BudgetAddress(budget.Owner, reason.Parts!.Group, $"regel-{budget.LineId}");
        return reason.Change == DepositChange.New
            ? address.Replace("#", $"&{BudgetForms.On(Month, Month, Household)}#")
            : address;
    }

    public static string Name(DepositReason reason) => string.Join(", ",
        new[] { Subject(reason), Dutch.Names(reason.Persons) }.Where(part => part.Length > 0));

    public static string Between(int index, int count) => index > 0 && index == count - 1 ? " and " : ", ";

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
        var (now, next) = (outlook.Now, outlook.Next);
        IReadOnlyList<DepositRow> rows = next.Shares.Count == 0
            ? [new DepositRow("Total", now.ToDeposit, next.ToDeposit)]
            : next.Shares.Select(share => share.Owner)
                .Concat(now.Shares.Select(share => share.Owner))
                .Concat(now.Own.Concat(next.Own).Select(costs => costs.Owner))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select(person => new DepositRow(
                    person, now.Shares.Count == 0 ? null : now.Should(person), next.Should(person)))
                .ToList();
        var totals = 2;
        var parts = totals + now.Own.Concat(next.Own).Sum(costs => costs.Lines.Count)
            + next.Reasons.Sum(reason => reason.LineIds.Count);
        return new DepositNews(next.Month, now.Month, outlook.NextStart, rows, next.Reasons, next.ToDeposit - now.ToDeposit, parts)
        {
            Household = outlook.Months ?? HouseholdMonths.Calendar,
        };
    }
}
