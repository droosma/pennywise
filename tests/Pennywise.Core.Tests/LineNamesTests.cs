namespace Pennywise.Core.Tests;

public sealed class LineNamesTests
{
    private static readonly DateOnly March = new(2027, 3, 1);

    [Theory]
    [InlineData("people", "medicines", "People", "Medicines")]
    [InlineData("PEOPLE", "Food", "People", "Food")]
    [InlineData("Home", "medicines", "Home", "medicines")]
    public void A_group_and_a_name_take_the_spelling_that_the_budget_has(
        string group, string name, string spelledGroup, string spelledName)
    {
        Assert.Equal((spelledGroup, spelledName), LineNames.Spelled([Line(null)], "joint", group, name));
    }

    [Theory]
    [InlineData("joint", "Kim", "kim", true)]
    [InlineData("joint", "Kim", "Sam", false)]
    [InlineData("joint", "Kim", null, false)]
    [InlineData("joint", null, null, true)]
    [InlineData("joint", null, "Other", true)]
    [InlineData("Robin", "Kim", "Kim", false)]
    public void The_same_budget_group_name_and_part_is_taken(string owner, string? has, string? asked, bool taken)
    {
        Assert.Equal(taken, LineNames.Taken([Line(has)], owner, "People", "Medicines", asked, March) is not null);
    }

    [Theory]
    [InlineData("2027-03-01", null, false)]
    [InlineData("2027-04-01", null, true)]
    [InlineData("2027-05-01", "2027-05-01", false)]
    public void A_line_that_stops_before_the_new_one_starts_leaves_its_place(string stop, string? start, bool taken)
    {
        var line = Line("Kim", start is null ? null : DateOnly.Parse(start)) with { StoppedFrom = DateOnly.Parse(stop) };

        Assert.Equal(taken, LineNames.Taken([line], "joint", "People", "Medicines", "Kim", March) is not null);
    }

    private static BudgetLine Line(string? part, DateOnly? from = null) => new(
        1, "joint", "People", "Medicines", part, LineKind.Bill, [new AmountVersion(10, Rhythm.Monthly, from)], null);
}
