namespace Pennywise.Core.Tests;

public sealed class PersonNameTests
{
    [Theory]
    [InlineData("Robin", null)]
    [InlineData("", "Type a name.")]
    [InlineData("JOINT", "Joint is the budget of both. Type the name of a person.")]
    [InlineData("sam", "There is already a person Sam. Choose that name in the list.")]
    public void A_name_is_not_empty_not_joint_and_not_taken_in_other_capitals(string name, string? refusal) =>
        Assert.Equal(refusal, PersonName.Refusal(name, ["Sam"]));

    [Fact]
    public void A_name_is_at_most_100_characters() =>
        Assert.Equal("Use at most 100 characters.", PersonName.Refusal(new string('k', 101), []));

    [Fact]
    public void A_person_without_lines_or_income_has_a_budget_and_no_share()
    {
        var view = BudgetView.Of([], [new Income("Sam", 3000m, null)], BudgetView.Joint, new DateOnly(2027, 1, 1),
            persons: ["Robin", "Sam"]);

        Assert.Equal(["Robin", "Sam"], view.Members.Select(member => member.Owner));
        Assert.Null(view.Members[0].Share);
        Assert.Null(view.Members[0].Income);
    }
}
