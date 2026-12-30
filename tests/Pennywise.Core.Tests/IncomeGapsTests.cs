namespace Pennywise.Core.Tests;

public sealed class IncomeGapsTests
{
    private static readonly DateOnly January = new(2027, 1, 1);

    [Fact]
    public void Months_between_two_incomes_and_after_the_last_one_are_gaps()
    {
        var gaps = IncomeGaps.In(January,
        [
            Income(new(2027, 6, 1), new DateOnly(2027, 8, 31)),
            Income(January, new DateOnly(2027, 3, 31)),
        ]);

        Assert.Equal(
            [new IncomeGap(new(2027, 4, 1), new(2027, 5, 1)), new IncomeGap(new(2027, 9, 1), null)],
            gaps);
    }

    [Fact]
    public void Incomes_that_follow_or_overlap_each_other_leave_no_gap()
    {
        var gaps = IncomeGaps.In(January,
        [
            Income(new(2026, 1, 1), new DateOnly(2027, 6, 30)),
            Income(new(2027, 2, 1), new DateOnly(2027, 3, 31)),
            Income(new(2027, 7, 1), null),
        ]);

        Assert.Empty(gaps);
    }

    [Fact]
    public void Without_an_income_or_with_an_income_of_zero_every_month_is_a_gap()
    {
        Assert.Equal([new IncomeGap(January, null)], IncomeGaps.In(January, []));
        Assert.Equal([new IncomeGap(January, null)], IncomeGaps.In(January, [Income(January, null) with { PerMonth = 0 }]));
    }

    private static IncomePeriod Income(DateOnly from, DateOnly? upTo) => new("Sam", "Income", 1000m, from, upTo);
}
