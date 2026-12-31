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

    [Fact]
    public void The_whole_line_is_every_part_with_the_opened_one_first()
    {
        var (car, home) = (Line("car"), Line("home") with { Id = 2 });
        var other = Line("home") with { Id = 3, Group = "Home" };

        Assert.Equal([home, car], LineNames.Whole([car, home, other], home));
    }

    [Fact]
    public void The_groups_are_those_of_the_budget_that_still_have_a_line()
    {
        var people = Line(null);
        var car = people with { Id = 2, Group = "Car" };
        var stopped = people with { Id = 3, Group = "Boat", StoppedFrom = March };
        var theirs = people with { Id = 4, Group = "Hobby", Owner = "Kim" };

        Assert.Equal(["Car", "People"], LineNames.Groups([people, car, stopped, theirs], "joint", March));
    }

    [Theory]
    [InlineData("people", "MEDICINES", null, true)]
    [InlineData("Car", "Medicines", null, false)]
    [InlineData("People", "Medicines", "2027-03-01", false)]
    public void A_name_is_held_in_a_group_by_a_line_that_still_counts(string group, string name, string? stop, bool held)
    {
        var line = Line("Kim") with { StoppedFrom = stop is null ? null : DateOnly.Parse(stop) };

        Assert.Equal(held, LineNames.Holds([line], "joint", group, name, March));
    }

    [Fact]
    public void A_group_is_spelled_as_it_is_in_the_budget()
    {
        Assert.Equal("People", LineNames.SpelledGroup([Line(null)], "joint", "people"));
        Assert.Equal("people", LineNames.SpelledGroup([Line(null)], "Kim", "people"));
    }

    private static BudgetLine Line(string? part, DateOnly? from = null) => new(
        1, "joint", "People", "Medicines", part, LineKind.Bill, [new AmountVersion(10, Rhythm.Monthly, from)], null);
}
