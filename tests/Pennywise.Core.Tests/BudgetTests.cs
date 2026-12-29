using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class BudgetTests
{
    private static readonly DateOnly June30 = new(2026, 6, 30);
    private static readonly DateOnly July1 = new(2026, 7, 1);

    public static TheoryData<int, Rhythm, decimal> PerYearTable => new()
    {
        { 100, Rhythm.Monthly, 1200m },
        { 90, Rhythm.EveryMonths(3), 360m },
        { 600, Rhythm.Yearly, 600m },
        { 28, Rhythm.EveryWeeks(4), 365.25m },
    };

    [Theory]
    [MemberData(nameof(PerYearTable))]
    public void An_amount_and_its_rhythm_give_the_cost_per_year(int amount, Rhythm rhythm, decimal perYear) =>
        Assert.Equal(perYear, Line(new AmountVersion(amount, rhythm, null)).PerYear(July1));

    [Fact]
    public void The_cost_per_month_is_a_twelfth_of_the_year_without_rounding() =>
        Assert.Equal(100m / 12, Line(new AmountVersion(100, Rhythm.Yearly, null)).PerMonth(July1));

    [Fact]
    public void A_later_version_does_not_change_an_earlier_date()
    {
        var before = Line(Monthly(100, null));
        var after = Line(Monthly(100, null), Monthly(120, July1));

        Assert.Equal(before.PerYear(June30), after.PerYear(June30));
        Assert.Equal(before.On(June30), after.On(June30));
        Assert.Equal(1440m, after.PerYear(July1));
    }

    [Fact]
    public void The_version_that_started_last_counts_in_any_order()
    {
        var line = Line(Monthly(130, July1), Monthly(100, null), Monthly(120, new DateOnly(2026, 3, 1)));

        Assert.Equal(120m, line.On(June30)?.Amount);
        Assert.Equal(130m, line.On(July1)?.Amount);
    }

    [Fact]
    public void Of_two_versions_from_the_same_date_the_one_added_last_counts() =>
        Assert.Equal(125m, Line(Monthly(120, July1), Monthly(125, July1)).On(July1)?.Amount);

    [Fact]
    public void A_line_costs_nothing_before_its_first_version_starts()
    {
        var line = Line(Monthly(100, July1));

        Assert.Null(line.On(June30));
        Assert.Equal(0m, line.PerYear(June30));
    }

    [Fact]
    public void A_stopped_line_costs_nothing_from_the_stop_date()
    {
        var may1 = new DateOnly(2026, 5, 1);
        var line = Line(Monthly(100, null)) with { StoppedFrom = may1 };

        Assert.Equal(1200m, line.PerYear(may1.AddDays(-1)));
        Assert.Null(line.On(may1));
        Assert.Equal(0m, line.PerYear(may1));
        Assert.Equal(0m, line.PerMonth(may1));
    }

    [Fact]
    public void A_refund_counts_negative()
    {
        var line = Line(Monthly(50, null)) with { Kind = LineKind.Refund };

        Assert.Equal(-600m, line.PerYear(July1));
        Assert.Equal(-50m, line.PerMonth(July1));
    }

    private static AmountVersion Monthly(decimal amount, DateOnly? from) => new(amount, Rhythm.Monthly, from);

    private static BudgetLine Line(params AmountVersion[] versions) =>
        new(1, "joint", "Home", "Insurance", null, LineKind.Bill, versions, null);
}
