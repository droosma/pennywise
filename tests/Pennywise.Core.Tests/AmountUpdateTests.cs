namespace Pennywise.Core.Tests;

public sealed class AmountUpdateTests
{
    private static readonly DateOnly January = new(2027, 1, 1);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 0)]
    [InlineData(12, 0)]
    [InlineData(7, 0)]
    [InlineData(0, 4)]
    public void The_fraction_gives_the_amount_per_year(int months, int weeks)
    {
        var rhythm = months > 0 ? Rhythm.EveryMonths(months) : Rhythm.EveryWeeks(weeks);

        foreach (var kind in new[] { LineKind.Bill, LineKind.Refund })
        {
            var (times, over) = AmountUpdate.PerYearFraction(kind, rhythm);

            Assert.Equal(BudgetLine.PerYear(kind, new AmountVersion(84m, rhythm, null)), 84m * times / over, 20);
        }
    }

    [Fact]
    public void Only_the_changed_lines_get_the_new_amount_from_its_date()
    {
        var water = Line(1, 20);
        var power = Line(2, 30);

        var after = AmountUpdate.Apply([water, power], [new NewAmount(1, new AmountVersion(25, Rhythm.Monthly, January))]);

        Assert.Equal((20m, 25m), (after[0].On(January.AddDays(-1))!.Amount, after[0].On(January)!.Amount));
        Assert.Same(power, after[1]);
    }

    [Fact]
    public void A_new_amount_wins_over_an_earlier_one_from_the_same_date()
    {
        var water = Line(1, 20);
        var first = AmountUpdate.Apply([water], [new NewAmount(1, new AmountVersion(25, Rhythm.Monthly, January))]);

        var after = AmountUpdate.Apply(first, [new NewAmount(1, new AmountVersion(27, Rhythm.Monthly, January))]);

        Assert.Equal((20m, 27m), (after[0].On(January.AddDays(-1))!.Amount, after[0].On(January)!.Amount));
    }

    private static BudgetLine Line(long id, decimal amount) =>
        new(id, "joint", "Home", $"Line {id}", null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Monthly, null)], null);
}
