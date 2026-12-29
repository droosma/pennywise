namespace Pennywise.Core;

/// <summary>How often a bill comes: every N months or every N weeks.</summary>
public readonly record struct Rhythm
{
    private Rhythm(int months, int weeks) => (Months, Weeks) = (months, weeks);

    public int Months { get; }
    public int Weeks { get; }

    public static Rhythm EveryMonths(int count) => new(Positive(count), 0);
    public static Rhythm EveryWeeks(int count) => new(0, Positive(count));

    public static readonly Rhythm Monthly = EveryMonths(1);
    public static readonly Rhythm Yearly = EveryMonths(12);

    /// <summary>The date of the next payment after one on <paramref name="paid"/>.</summary>
    public DateOnly Next(DateOnly paid) => Months > 0 ? paid.AddMonths(Months) : paid.AddDays(Weeks * 7);

    private static int Positive(int count) =>
        count > 0 ? count : throw new ArgumentOutOfRangeException(nameof(count), count, "A rhythm is at least 1.");
}
