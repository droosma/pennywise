namespace Pennywise.Core.Tests;

public sealed class LineNamesTests
{
    private static readonly DateOnly March = new(2027, 3, 1);

    [Theory]
    [InlineData("people", "medicines", "People", "Medicines")]
    [InlineData("PEOPLE", "Food", "People", "Food")]
    [InlineData(" people ", " medicines ", "People", "Medicines")]
    [InlineData("Home", "medicines", "Home", "medicines")]
    public void A_group_and_a_name_take_the_spelling_that_the_budget_has(
        string group, string name, string spelledGroup, string spelledName)
    {
        var place = Place([Line(null)], Line(null) with { Group = group, Name = name });

        Assert.Equal((spelledGroup, spelledName), (place.Group, place.Name));
    }

    [Theory]
    [InlineData(null, "Car")]
    [InlineData("2027-03-01", "CAR")]
    public void A_group_of_stopped_lines_does_not_decide_the_spelling_when_a_running_one_has_another(
        string? stop, string spelled)
    {
        var first = Line(null) with { Group = "Car", StoppedFrom = stop is null ? null : DateOnly.Parse(stop) };
        var second = Line(null) with { Id = 2, Group = "CAR", Name = "Fuel" };

        Assert.Equal(spelled, Place([first, second], Line(null) with { Group = "car", Name = "Tyres" }).Group);
    }

    [Theory]
    [InlineData("Car", "2027-01-01", null, "Car")]
    [InlineData("Car", null, null, "car")]
    [InlineData("Car", "2027-01-01", "2027-01-01", "car")]
    [InlineData("CAR", "2027-01-01", null, "car")]
    public void A_running_line_keeps_its_spelling_next_to_stopped_lines_only(
        string typed, string? otherStop, string? ownStop, string spelled)
    {
        var other = Line(null) with { Group = "car", StoppedFrom = otherStop is null ? null : DateOnly.Parse(otherStop) };
        var stored = Line(null) with
        {
            Id = 2, Group = "Car", Name = "Fuel", StoppedFrom = ownStop is null ? null : DateOnly.Parse(ownStop),
        };

        var place = LineNames.Place([other], [stored with { Group = typed, StoppedFrom = null }], March, stored: stored);

        Assert.Equal(spelled, place.Group);
    }

    [Fact]
    public void Another_budget_does_not_decide_the_spelling()
    {
        Assert.Equal("people", Place([Line(null)], Line(null) with { Owner = "Kim", Group = "people" }).Group);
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
        Assert.Equal(taken, Place([Line(has)], Line(asked, March) with { Owner = owner }).Taken is not null);
    }

    [Theory]
    [InlineData("2027-03-01", null, false)]
    [InlineData("2027-04-01", null, true)]
    [InlineData("2027-05-01", "2027-05-01", false)]
    public void A_line_that_stops_before_the_new_one_starts_leaves_its_place(string stop, string? start, bool taken)
    {
        var line = Line("Kim", start is null ? null : DateOnly.Parse(start)) with { StoppedFrom = DateOnly.Parse(stop) };

        Assert.Equal(taken, Place([line], Line("Kim", March)).Taken is not null);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("2027-03-01", false)]
    public void A_stop_before_the_day_from_which_it_counts_leaves_its_place(string? since, bool taken)
    {
        var line = Line(null) with { StoppedFrom = March };

        var place = LineNames.Place([line], [Line(null) with { Id = 2 }], March,
            since: since is null ? null : DateOnly.Parse(since));

        Assert.Equal(taken, place.Taken is not null);
    }

    [Theory]
    [InlineData("people", "MEDICINES", null, true)]
    [InlineData("Car", "Medicines", null, false)]
    [InlineData("People", "Medicines", "2027-03-01", false)]
    public void A_name_is_held_for_a_whole_line_by_any_part_that_still_counts(
        string group, string name, string? stop, bool held)
    {
        var line = Line("Kim") with { StoppedFrom = stop is null ? null : DateOnly.Parse(stop) };

        var place = LineNames.Place([line], [Line(null) with { Id = 2, Group = group, Name = name }], March,
            wholeName: true, since: March);

        Assert.Equal(held, place.Taken is not null);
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

    private static LinePlace Place(IReadOnlyList<BudgetLine> others, BudgetLine placed) =>
        LineNames.Place(others, [placed], March);

    private static BudgetLine Line(string? part, DateOnly? from = null) => new(
        1, "joint", "People", "Medicines", part, LineKind.Bill, [new AmountVersion(10, Rhythm.Monthly, from)], null);
}
