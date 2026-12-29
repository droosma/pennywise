namespace Pennywise.Core.Tests;

public sealed class BudgetPeriodTests
{
    private static readonly DateOnly March = new(2027, 3, 1);
    private static readonly DateOnly July = new(2027, 7, 1);
    private static readonly DateOnly? None = null;

    private static BudgetLine Line(DateOnly? stoppedFrom, params DateOnly?[] starts) =>
        new(1, BudgetView.Joint, "Wonen", "Water", null, LineKind.Bill,
            starts.Select(from => new AmountVersion(20, Rhythm.Monthly, from)).ToList(), stoppedFrom);

    [Fact]
    public void A_change_ends_at_the_next_version_or_the_stop()
    {
        Assert.Equal(July, Line(null, None, July).NextChangeAfter(March));
        Assert.Equal(July, Line(July, None).NextChangeAfter(March));
        Assert.Null(Line(null, None, March).NextChangeAfter(March));
    }

    [Fact]
    public void A_line_starts_at_its_first_version_unless_one_has_no_date()
    {
        Assert.Equal(March, Line(null, July, March).Start);
        Assert.Null(Line(null, None, March).Start);
    }

    [Fact]
    public void The_amount_of_a_stopped_line_is_still_known()
    {
        var line = Line(March, None);

        Assert.Null(line.On(July));
        Assert.Equal(20, line.IgnoringStop(July)!.Amount);
    }
}
