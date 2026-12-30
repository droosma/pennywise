using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class ScenarioTests
{
    private static readonly DateOnly February = new(2026, 2, 1);
    private static readonly DateOnly March = new(2026, 3, 1);
    private static readonly DateOnly April = new(2026, 4, 1);
    private static readonly DateOnly May = new(2026, 5, 1);

    [Fact]
    public void A_line_that_stops_from_a_month_costs_nothing_from_that_month()
    {
        BudgetLine[] lines = [Line(1, 100), Line(2, 50)];
        Cut[] cuts = [new(2, CutKind.Stops, null, March)];

        Assert.Equal(150m, ScenarioCosts.In(February, lines, cuts).Sum(line => line.Then));
        Assert.Equal(100m, ScenarioCosts.In(March, lines, cuts).Sum(line => line.Then));
        Assert.Equal(150m, ScenarioCosts.In(March, lines, cuts).Sum(line => line.Now));
    }

    [Fact]
    public void A_cut_counts_for_the_whole_month_of_its_date()
    {
        Cut[] cuts = [new(1, CutKind.Stops, null, new DateOnly(2026, 3, 31))];

        Assert.Equal(0m, Assert.Single(ScenarioCosts.In(March, [Line(1, 100)], cuts)).Then);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(95)]
    public void A_cheaper_line_costs_the_new_amount_also_when_that_is_higher(int perMonth)
    {
        Cut[] cuts = [new(1, CutKind.Cheaper, perMonth, March)];

        var line = Assert.Single(ScenarioCosts.In(March, [Line(1, 80)], cuts));

        Assert.Equal((CutKind.Cheaper, 80m, (decimal)perMonth), (line.Kind, line.Now, line.Then));
    }

    [Fact]
    public void A_refund_counts_negative_also_when_it_is_changed()
    {
        BudgetLine[] lines = [Line(1, 40, LineKind.Refund), Line(2, 60, LineKind.Refund)];
        Cut[] cuts = [new(2, CutKind.Cheaper, 25, March)];

        var result = ScenarioCosts.In(March, lines, cuts);

        Assert.Equal([-40m, -60m], result.Select(line => line.Now));
        Assert.Equal([-40m, -25m], result.Select(line => line.Then));
    }

    [Fact]
    public void A_later_change_of_the_real_budget_counts_for_a_line_without_a_cut()
    {
        var changesInMay = new AmountVersion[] { new(100, Rhythm.Monthly, null), new(120, Rhythm.Monthly, May) };
        BudgetLine[] lines = [Line(1, 0) with { Versions = changesInMay }, Line(2, 0) with { Versions = changesInMay }];
        Cut[] cuts = [new(2, CutKind.Cheaper, 30, March)];

        Assert.Equal([100m, 30m], ScenarioCosts.In(April, lines, cuts).Select(line => line.Then));
        Assert.Equal([120m, 30m], ScenarioCosts.In(May, lines, cuts).Select(line => line.Then));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CutKind.MustStay)]
    [InlineData(CutKind.Cheaper)]
    [InlineData(CutKind.Stops)]
    public void A_line_that_is_stopped_in_the_real_budget_costs_nothing(CutKind? kind)
    {
        Cut[] cuts = kind is { } chosen ? [new(1, chosen, chosen == CutKind.Cheaper ? 30 : null, February)] : [];

        var line = Assert.Single(ScenarioCosts.In(April, [Line(1, 100) with { StoppedFrom = March }], cuts));

        Assert.Equal((0m, 0m), (line.Now, line.Then));
    }

    [Fact]
    public void A_cut_for_a_line_that_no_longer_exists_is_ignored()
    {
        Cut[] cuts = [new(9, CutKind.Cheaper, 500, March)];

        var line = Assert.Single(ScenarioCosts.In(March, [Line(1, 100)], cuts));

        Assert.Equal((CutKind.MustStay, 100m), (line.Kind, line.Then));
    }

    [Fact]
    public void Without_a_cut_a_saving_line_stops_and_a_bill_stays()
    {
        var result = ScenarioCosts.In(March, [Line(1, 200, LineKind.Saving), Line(2, 100)], []);

        Assert.Equal([CutKind.Stops, CutKind.MustStay], result.Select(line => line.Kind));
        Assert.Equal([200m, 100m], result.Select(line => line.Now));
        Assert.Equal([0m, 100m], result.Select(line => line.Then));
    }

    [Fact]
    public void A_saving_line_with_a_cut_costs_what_it_costs_now_before_the_cut_starts()
    {
        Cut[] cuts = [new(1, CutKind.Stops, null, March)];

        var line = Assert.Single(ScenarioCosts.In(February, [Line(1, 200, LineKind.Saving)], cuts));

        Assert.Equal((CutKind.Stops, 200m), (line.Kind, line.Then));
    }

    [Fact]
    public void The_input_lines_stay_the_same_objects_with_the_same_values()
    {
        BudgetLine[] lines = [Line(1, 100), Line(2, 50, LineKind.Saving)];
        var before = lines.Select(line => (Line: line, Copy: line with { Versions = line.Versions.ToArray() })).ToList();
        Cut[] cuts = [new(1, CutKind.Cheaper, 30, March)];

        var result = ScenarioCosts.In(March, lines, cuts);

        foreach (var ((original, copy), index) in before.Select((pair, index) => (pair, index)))
        {
            Assert.Same(original, lines[index]);
            Assert.Same(original, result[index].Line);
            Assert.Equal(copy.Versions, original.Versions);
            Assert.Equal(copy with { Versions = original.Versions }, original);
        }
    }

    private static BudgetLine Line(long id, decimal amount, LineKind kind = LineKind.Bill) =>
        new(id, BudgetView.Joint, "Home", $"Line {id}", null, kind, [new AmountVersion(amount, Rhythm.Monthly, null)], null);
}
