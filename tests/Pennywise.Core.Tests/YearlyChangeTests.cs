using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class YearlyChangeTests
{
    [Fact]
    public void A_higher_cost_has_the_difference_and_the_share_of_the_old_cost() =>
        Assert.Equal(new YearlyChange(60m, 0.25m), YearlyChange.Between(240m, 300m));

    [Fact]
    public void A_higher_refund_lowers_the_cost() =>
        Assert.Equal(new YearlyChange(-120m, -1m), YearlyChange.Between(-120m, -240m));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void Without_an_old_amount_there_is_no_share(int? before) =>
        Assert.Equal(new YearlyChange(240m, null), YearlyChange.Between(before, 240m));

    [Fact]
    public void A_weekly_amount_counts_for_a_year_of_days() =>
        Assert.Equal(365.25m, BudgetLine.PerYear(LineKind.Bill, new AmountVersion(7, Rhythm.EveryWeeks(1), null)));
}
