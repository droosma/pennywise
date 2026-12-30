namespace Pennywise.Core.Tests;

public sealed class TogetherTests
{
    private static readonly DateOnly Date = new(2027, 1, 1);
    private static readonly string[] Persons = ["Kim", "Sam"];
    private static readonly Dictionary<(long, long), bool> Never = [];

    [Fact]
    public void The_same_name_for_the_other_person_is_ticked()
    {
        var offer = Assert.Single(Together.Offers(
            [Line(1, "Health", "Kim", 165), Line(2, "Health", "Sam", 165)], 1, Date, Persons, Never));

        Assert.Equal((2L, true, true), (offer.Line.Id, offer.OtherPart, offer.Ticked));
    }

    [Fact]
    public void Parts_that_are_no_persons_are_offered_without_a_tick()
    {
        var offer = Assert.Single(Together.Offers(
            [Line(1, "Mortgage", "Interest", 300), Line(2, "Mortgage", "Repayment", 300)], 1, Date, Persons, Never));

        Assert.False(offer.Ticked);
    }

    [Fact]
    public void Lines_without_a_part_in_one_group_are_offered_without_a_tick()
    {
        var offer = Assert.Single(Together.Offers(
            [Line(1, "Pest control", null, 200), Line(2, "Coffee machine", null, 200)], 1, Date, Persons, Never));

        Assert.Equal((false, false), (offer.OtherPart, offer.Ticked));
    }

    [Fact]
    public void A_cent_another_kind_rhythm_budget_group_or_name_is_not_offered()
    {
        var offers = Together.Offers(
            [
                Line(1, "Health", "Kim", 165),
                Line(2, "Health", "Sam", 165.01m),
                Line(3, "Health", "Sam", 165) with { Kind = LineKind.Reserve },
                Line(4, "Health", "Sam", 165, Rhythm.Yearly),
                Line(5, "Health", "Sam", 165) with { Owner = "Sam" },
                Line(6, "Health", "Sam", 165) with { Group = "Other" },
                Line(7, "Healthcare", "Sam", 165),
                Line(8, "Health", "Sam", 165) with { StoppedFrom = Date },
            ], 1, Date, Persons, Never);

        Assert.Empty(offers);
    }

    [Fact]
    public void The_choice_of_the_last_time_goes_before_the_rule()
    {
        BudgetLine[] lines =
        [
            Line(1, "Health", "Kim", 165), Line(2, "Health", "Sam", 165), Line(3, "Pest control", null, 165),
            Line(4, "Health", null, 165), Line(5, "Phone", "Robin", 165),
        ];
        var lastTime = new Dictionary<(long, long), bool> { [(1, 2)] = false, [(1, 5)] = true };

        var offers = Together.Offers(lines, 1, Date, Persons, lastTime);

        Assert.Equal([(2L, false), (5L, true)], offers.Select(offer => (offer.Line.Id, offer.Ticked)));
    }

    private static BudgetLine Line(long id, string name, string? part, decimal amount, Rhythm? rhythm = null) => new(
        id, BudgetView.Joint, "People", name, part, LineKind.Bill,
        [new AmountVersion(amount, rhythm ?? Rhythm.Monthly, null)], null);
}
