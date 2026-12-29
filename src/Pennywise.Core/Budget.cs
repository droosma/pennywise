namespace Pennywise.Core;

public enum LineKind { Bill, Reserve, Saving, Refund }

public sealed record AmountVersion(decimal Amount, Rhythm Rhythm, DateOnly? From);

public sealed record BudgetLine(long Id, string Owner, string Group, string Name, string? Part, LineKind Kind,
    IReadOnlyList<AmountVersion> Versions, DateOnly? StoppedFrom)
{
    public AmountVersion? On(DateOnly date) =>
        date >= StoppedFrom
            ? null
            : Versions
                .Where(version => version.From is null || version.From <= date)
                .OrderBy(version => version.From ?? DateOnly.MinValue)
                .LastOrDefault();

    public DateOnly? Start => Versions.Any(version => version.From is null) ? null : Versions.Min(version => version.From);

    public DateOnly? NextChangeAfter(DateOnly date) =>
        Versions.Select(version => version.From).Append(StoppedFrom).Where(from => from > date).Min();

    public AmountVersion? IgnoringStop(DateOnly date) => (this with { StoppedFrom = null }).On(date);

    public decimal PerYear(DateOnly date)
    {
        if (On(date) is not { } version)
        {
            return 0m;
        }

        var perYear = version.Rhythm.Months > 0
            ? version.Amount * 12 / version.Rhythm.Months
            : version.Amount * 365.25m / (7 * version.Rhythm.Weeks);

        return Kind == LineKind.Refund ? -perYear : perYear;
    }

    public decimal PerMonth(DateOnly date) => PerYear(date) / 12;
}
