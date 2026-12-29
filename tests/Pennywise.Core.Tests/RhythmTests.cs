using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class RhythmTests
{
    [Fact]
    public void A_yearly_bill_comes_back_after_a_year() =>
        Assert.Equal(new DateOnly(2027, 3, 1), Rhythm.Yearly.Next(new DateOnly(2026, 3, 1)));

    [Fact]
    public void A_bill_every_four_weeks_moves_through_the_months() =>
        Assert.Equal(new DateOnly(2026, 2, 26), Rhythm.EveryWeeks(4).Next(new DateOnly(2026, 1, 29)));

    [Fact]
    public void A_bill_on_the_31st_comes_on_the_last_day_of_a_short_month() =>
        Assert.Equal(new DateOnly(2026, 2, 28), Rhythm.Monthly.Next(new DateOnly(2026, 1, 31)));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_rhythm_of_zero_or_less_is_refused(int count)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Rhythm.EveryMonths(count));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rhythm.EveryWeeks(count));
    }
}
