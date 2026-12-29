using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class BudgetViewTests
{
    private static readonly DateOnly June30 = new(2026, 6, 30);
    private static readonly DateOnly July1 = new(2026, 7, 1);

    [Fact]
    public void The_total_is_the_sum_of_the_groups_and_a_group_of_its_lines()
    {
        var view = View(Line("Home", "Power", 100), Line("Home", "Water", 20), Line("Car", "Fuel", 30));

        Assert.Equal(["Home", "Car"], view.All.Rows.Select(row => row.Name));
        Assert.Equal([1440m, 360m], view.All.Rows.Select(row => row.Total.PerYear));
        Assert.Equal(new Amounts(150m, 1800m), view.All.Total);
    }

    [Fact]
    public void Lines_with_parts_are_one_row_with_the_sum_of_the_parts()
    {
        var view = View(Line("Home", "Mortgage", 500, part: "Interest"), Line("Home", "Mortgage", 300, part: "Repayment"));

        var mortgage = Assert.Single(Assert.Single(view.All.Rows).Rows);
        Assert.Equal("Mortgage", mortgage.Name);
        Assert.Null(mortgage.Version);
        Assert.Equal(9600m, mortgage.Total.PerYear);
        Assert.Equal(["Interest", "Repayment"], mortgage.Rows.Select(row => row.Name));
    }

    [Fact]
    public void A_total_shows_the_cents_that_rounding_each_part_leaves()
    {
        var view = View(Line("A", "One", 100, Rhythm.Yearly), Line("B", "Two", 100, Rhythm.Yearly), Line("C", "Three", 100, Rhythm.Yearly));

        Assert.Equal(25m, view.All.Total.PerMonth);
        Assert.Equal(new Amounts(0.01m, 0m), view.All.Rounding);
    }

    [Fact]
    public void Only_the_lines_of_the_person_and_of_the_date_count()
    {
        BudgetLine[] lines =
        [
            Line("Home", "Power", 100),
            Line("Home", "Later", 50, from: July1),
            Line("Home", "Stopped", 70) with { StoppedFrom = June30 },
            Line("Fun", "Sport", 25, owner: "first"),
        ];

        Assert.Equal(1200m, BudgetView.Of(lines, [], BudgetView.Joint, June30).All.Total.PerYear);
        Assert.Equal(300m, BudgetView.Of(lines, [], "first", June30).All.Total.PerYear);
    }

    [Fact]
    public void Each_person_has_the_income_of_the_date_and_a_share_of_the_joint_costs()
    {
        BudgetLine[] lines = [Line("Home", "Power", 100), Line("Fun", "Sport", 25, owner: "third")];
        Income[] incomes = [new("first", 3000, null), new("first", 9000, July1), new("second", 2000, null)];

        var view = BudgetView.Of(lines, incomes, "third", June30);

        Assert.Equal(100m, view.JointPerMonth);
        Assert.Equal(["first", "second", "third"], view.Members.Select(member => member.Owner));
        Assert.Equal([3000m, 2000m, null], view.Members.Select(member => member.Income?.Amount));
        Assert.Equal([60m, 40m, null], view.Members.Select(member => member.Share?.PerMonth));
    }

    private static BudgetView View(params BudgetLine[] lines) => BudgetView.Of(lines, [], BudgetView.Joint, July1);

    private static BudgetLine Line(string group, string name, decimal amount, Rhythm? rhythm = null,
        DateOnly? from = null, string owner = BudgetView.Joint, string? part = null) =>
        new(1, owner, group, name, part, LineKind.Bill, [new AmountVersion(amount, rhythm ?? Rhythm.Monthly, from)], null);
}
