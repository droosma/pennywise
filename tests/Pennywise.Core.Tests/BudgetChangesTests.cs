using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class BudgetChangesTests
{
    private static readonly DateOnly Started = new(2026, 6, 30);
    private static readonly HashSet<long> FirstDay = [1, 2];

    [Fact]
    public void A_budget_with_only_its_first_import_has_no_rows()
    {
        var changes = Of(Line(1, 20m), Line(2, 30m));

        Assert.Empty(changes.Steps);
        Assert.Equal(600m, changes.StartPerYear);
    }

    [Fact]
    public void A_new_a_stopped_and_a_later_line_are_steps_and_add_up_to_the_totals()
    {
        var lines = new[]
        {
            Line(1, 20m),
            Line(2, 30m, stopped: new(2026, 9, 1)),
            Line(3, 10m, from: new(2026, 8, 1)),
            Line(4, 40m, from: new(2027, 1, 1)),
        };

        var changes = Of(lines);

        Assert.Equal(
            [(3, new DateOnly(2026, 8, 1), 120m), (2, new DateOnly(2026, 9, 1), -360m), (4, new DateOnly(2027, 1, 1), 480m)],
            changes.Steps.OrderBy(step => step.Date).Select(step => ((int)step.Line.Id, step.Date, step.PerYear)));
        foreach (var date in new[] { Started, new DateOnly(2026, 8, 1), new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 1) })
            Assert.Equal(lines.Sum(line => line.PerYear(date)), changes.PerYearOn(date));
    }

    [Fact]
    public void An_amount_replaced_on_the_same_date_counts_once_and_one_put_back_not_at_all()
    {
        var replaced = Line(1, 20m) with { Versions = [Month(20m), Month(25m, new(2026, 8, 1)), Month(28m, new(2026, 8, 1))] };
        var putBack = Line(2, 30m) with { Versions = [Month(30m), Month(35m, new(2026, 8, 1)), Month(30m, new(2026, 8, 1))] };

        var step = Assert.Single(Of(replaced, putBack).Steps);

        Assert.Equal((20m, 28m, 96m), (step.Was!.Amount, step.Is!.Amount, step.PerYear));
    }

    [Fact]
    public void Another_rhythm_is_a_step_in_weeks_too()
    {
        var line = Line(1, 20m) with
        {
            Versions = [Month(20m), new AmountVersion(20m, Rhythm.EveryWeeks(4), new(2026, 8, 1))],
        };

        var step = Assert.Single(Of(line).Steps);

        Assert.Equal(20m * 365.25m / 28 - 240m, step.PerYear);
    }

    [Fact]
    public void A_new_line_typed_after_the_first_day_counts_as_new_also_when_it_counts_from_before()
    {
        var changes = Of(Line(3, 10m, from: new(2026, 3, 1)));

        var step = Assert.Single(changes.Steps);
        Assert.Null(step.Was);
        Assert.Equal(0m, changes.StartPerYear);
    }

    [Fact]
    public void A_line_typed_on_the_first_day_that_counts_from_before_is_part_of_the_start()
    {
        var changes = Of(Line(1, 10m, from: new(2026, 1, 1)));

        Assert.Empty(changes.Steps);
        Assert.Equal(120m, changes.StartPerYear);
    }

    [Fact]
    public void Parts_of_one_line_that_change_on_one_date_for_one_reason_are_one_row()
    {
        var lines = new[] { Part(1, "Sewage", 100m), Part(2, "Waste", 200m), Part(3, "Water", 300m) };

        var rows = BudgetChanges.Rows(Of(lines).Steps, step => step.Line.Id == 3 ? "Another reason" : "The letter");

        var together = Assert.Single(rows, row => row.Steps.Count == 2);
        Assert.Equal((300m, 320m, 20m), (together.Was!.Amount, together.Is!.Amount, together.PerYear));
        Assert.Equal(Rhythm.Yearly, together.Is.Rhythm);
        Assert.Single(rows, row => row.Steps.Count == 1);
    }

    [Theory]
    [InlineData(LineKind.Bill, LineKind.Bill, 220, 242)]
    [InlineData(LineKind.Bill, LineKind.Refund, 20, 22)]
    [InlineData(LineKind.Refund, LineKind.Bill, -20, -22)]
    [InlineData(LineKind.Refund, LineKind.Refund, 220, 242)]
    public void Parts_with_different_rhythms_are_shown_per_year_with_the_kind_of_each_part(
        LineKind monthly, LineKind yearly, int was, int now)
    {
        var lines = new[]
        {
            Part(1, "Sewage", 0m) with { Kind = monthly, Versions = [Month(10m), Month(11m, new(2026, 8, 1))] },
            Part(2, "Waste", 100m) with { Kind = yearly },
        };

        var row = Assert.Single(BudgetChanges.Rows(Of(lines).Steps, _ => null));

        Assert.Equal((was, now, Rhythm.Yearly), (row.Was!.Amount, row.Is!.Amount, row.Is.Rhythm));
        Assert.Equal(monthly == LineKind.Refund && yearly == LineKind.Refund ? was - now : now - was, row.PerYear);
    }

    [Fact]
    public void Biggest_first_sorts_by_the_size_of_the_difference_more_or_less_alike()
    {
        var rows = BudgetChanges.Rows(
            Of(Changed(1, 100m, 105m), Changed(2, 100m, 60m), Changed(3, 100m, 120m)).Steps, _ => null);

        Assert.Equal([-480m, 240m, 60m], BudgetChanges.BiggestFirst(rows).Select(row => row.PerYear));
    }

    private static BudgetChanges Of(params BudgetLine[] lines) => BudgetChanges.Of(lines, Started, FirstDay);

    private static AmountVersion Month(decimal amount, DateOnly? from = null) => new(amount, Rhythm.Monthly, from);

    private static BudgetLine Line(long id, decimal amount, DateOnly? from = null, DateOnly? stopped = null) =>
        new(id, BudgetView.Joint, "Home", $"Line {id}", null, LineKind.Bill, [Month(amount, from)], stopped);

    private static BudgetLine Changed(long id, decimal was, decimal now) =>
        Line(id, was) with { Versions = [Month(was), Month(now, new(2026, 8, 1))] };

    private static BudgetLine Part(long id, string part, decimal amount) =>
        new(id, BudgetView.Joint, "Home", "Local taxes", part, LineKind.Bill,
            [new(amount, Rhythm.Yearly, null), new(amount + 10m, Rhythm.Yearly, new(2026, 8, 1))], null);
}
