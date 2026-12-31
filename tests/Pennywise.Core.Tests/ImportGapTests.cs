using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class ImportGapTests
{
    private static readonly Period Stored = Days(10, 20);

    [Theory]
    [InlineData(27, 28, null, null)]
    [InlineData(28, 29, 20, 28)]
    [InlineData(15, 25, null, null)]
    [InlineData(1, 3, null, null)]
    [InlineData(1, 2, 2, 10)]
    public void Only_more_than_a_week_without_payments_is_a_gap(int first, int last, int? after, int? before) =>
        Assert.Equal(
            after is { } from ? Days(from, before!.Value) : null,
            ImportGap.Between(Stored, Days(first, last)));

    [Fact]
    public void Files_of_one_go_are_checked_together_with_what_is_stored()
    {
        Assert.Empty(ImportGap.Among(Days(20, 21), [Days(8, 15), Days(1, 2)]));
        Assert.Equal([Days(2, 12), Days(14, 25)], ImportGap.Among(null, [Days(25, 26), Days(1, 2), Days(12, 14)]));
        Assert.Empty(ImportGap.Among(Days(1, 30), [Days(2, 3), Days(28, 30)]));
        Assert.Empty(ImportGap.Among(null, [Days(1, 2)]));
    }

    private static Period Days(int first, int last) => new(new DateOnly(2026, 12, first), new DateOnly(2026, 12, last));
}
