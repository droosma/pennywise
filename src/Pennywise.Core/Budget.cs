namespace Pennywise.Core;

public enum LineKind { Bill, Reserve, Keep, Saving, Refund }

public sealed record AmountVersion(decimal Amount, Rhythm Rhythm, DateOnly? From);

public sealed record YearlyChange(decimal Amount, decimal? Fraction)
{
    public static YearlyChange Between(decimal? before, decimal after) =>
        new(after - (before ?? 0m), before is { } old && old != 0 ? (after - old) / Math.Abs(old) : null);
}

public sealed record BudgetLine(long Id, string Owner, string Group, string Name, string? Part, LineKind Kind,
    IReadOnlyList<AmountVersion> Versions, DateOnly? StoppedFrom, bool ThroughJoint = false)
{
    public string Title => Part is null ? Name : $"{Name} ({Part})";

    public bool PaidFromJoint => Owner == BudgetView.Joint || ThroughJoint;

    public bool SavesUp => Kind is LineKind.Reserve or LineKind.Keep;

    public decimal Goal(DateOnly date)
    {
        if (On(date) is not { } version)
        {
            return 0m;
        }

        return LongerThanAYear(version.Rhythm) ? version.Amount : PerYear(Kind, version);
    }

    public static bool LongerThanAYear(Rhythm rhythm) => rhythm.Months > 12 || rhythm.Weeks > 52;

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

        return PerYear(Kind, version);
    }

    public static decimal PerYear(LineKind kind, AmountVersion version)
    {
        var perYear = version.Rhythm.Months > 0
            ? version.Amount * 12 / version.Rhythm.Months
            : version.Amount * 365.25m / (7 * version.Rhythm.Weeks);

        return kind == LineKind.Refund ? -perYear : perYear;
    }

    public decimal PerMonth(DateOnly date) => PerYear(date) / 12;
}
