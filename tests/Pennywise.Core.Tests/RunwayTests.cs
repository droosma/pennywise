using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class RunwayTests
{
    private static readonly DateOnly January = new(2026, 1, 1);

    [Theory]
    [InlineData(10000, 0, 2000, 3000, 11)]
    [InlineData(10000, 1000, 2000, 3000, 10)]
    [InlineData(0, 0, 3000, 3000, null)]
    public void The_savings_run_out_in_the_first_month_below_the_amount_to_keep(
        int amount, int keep, int moneyIn, int moneyOut, int? runsOutInMonth)
    {
        var runway = Runways.Make(January, [Salary(moneyIn)], [], new Savings(amount, keep), [Line(1, moneyOut)], []);

        Assert.Equal(runsOutInMonth is { } number ? Month(number) : null, runway.RunsOutIn);
        Assert.Equal(Runways.Horizon, runway.Months.Count);
        Assert.Equal(amount + 10 * (moneyIn - moneyOut), runway.Months[9].Left);
    }

    [Fact]
    public void A_later_recovery_is_visible_after_the_savings_ran_out()
    {
        OneOff[] oneOffs = [new("Inheritance", 5000, Month(5))];

        var runway = Runways.Make(January, [], oneOffs, new Savings(250, 0), [Line(1, 100)], []);

        Assert.Equal(Month(3), runway.RunsOutIn);
        Assert.Equal(4750m, runway.Months[4].Left);
        Assert.Equal(-750m, runway.LowestLeft);
    }

    [Fact]
    public void Each_month_has_the_income_of_the_periods_that_include_it()
    {
        IncomePeriod[] incomes =
        [
            new("Sam", "Salary", 3000, January, Month(3)),
            new("Sam", "Benefit", 2400, Month(4), Month(5)),
            new("Sam", "Lower benefit", 2200, Month(6), new DateOnly(2026, 12, 31)),
            new("Robin", "Salary", 2500, January, null),
        ];

        var runway = Runways.Make(January, incomes, [], new Savings(0, 0), [], []);

        var expected = Enumerable.Repeat(5500m, 3)
            .Concat(Enumerable.Repeat(4900m, 2))
            .Concat(Enumerable.Repeat(4700m, 7))
            .Concat(Enumerable.Repeat(2500m, 48));
        Assert.Equal(expected, runway.Months.Select(month => month.In));
    }

    [Fact]
    public void Periods_of_one_person_that_overlap_count_both()
    {
        IncomePeriod[] incomes =
        [
            new("Sam", "Benefit", 1500, January, null),
            new("Sam", "Part-time job", 800, new DateOnly(2026, 2, 15), Month(2)),
        ];

        var runway = Runways.Make(January, incomes, [], new Savings(0, 0), [], []);

        Assert.Equal([1500m, 2300m, 1500m], runway.Months.Take(3).Select(month => month.In));
    }

    [Fact]
    public void A_one_off_counts_only_in_its_month()
    {
        OneOff[] oneOffs = [new("Severance pay", 9000, new DateOnly(2026, 4, 20)), new("New roof", -4000, Month(6))];

        var runway = Runways.Make(January, [], oneOffs, new Savings(0, 0), [], []);

        Assert.Equal([0m, 0m, 0m, 9000m, 0m, -4000m], runway.Months.Take(6).Select(month => month.OneOffs));
        Assert.All(runway.Months.Skip(6), month => Assert.Equal(0m, month.OneOffs));
    }

    [Fact]
    public void Savings_that_last_the_whole_horizon_do_not_run_out()
    {
        var runway = Runways.Make(January, [], [], new Savings(6000, 0), [Line(1, 100)], []);

        Assert.Null(runway.RunsOutIn);
        Assert.Equal(0m, runway.LowestLeft);
    }

    [Fact]
    public void A_yearly_bill_that_uses_up_the_savings_exactly_does_not_run_out_early()
    {
        var yearly = Line(1, 0) with { Versions = [new AmountVersion(2000, Rhythm.Yearly, null)] };

        var runway = Runways.Make(January, [], [], new Savings(2000, 0), [yearly], []);

        Assert.Equal(Month(13), runway.RunsOutIn);
    }

    [Fact]
    public void The_amounts_of_all_months_add_up_to_the_last_amount_left()
    {
        BudgetLine[] lines = [Line(1, 1800), Line(2, 0) with { Versions = [new AmountVersion(1000, Rhythm.Yearly, null)] }];
        Cut[] cuts = [new(1, CutKind.Cheaper, 1500, Month(3))];

        var runway = Runways.Make(January, [Salary(1600)], [new("Holiday pay", 900, Month(5))], new Savings(5000, 0), lines, cuts);

        var total = runway.Months.Aggregate(5000m, (left, month) => left + (month.In + month.OneOffs - month.Out));
        Assert.Equal(total, runway.Months[^1].Left);
    }

    [Fact]
    public void A_cut_that_moves_the_end_by_one_month_has_effect_one()
    {
        Cut[] cuts = [new(2, CutKind.Stops, null, January)];

        var effect = Assert.Single(Effects(10000, 2000, [Line(1, 3000), Line(2, 100)], cuts));

        Assert.Equal((100m, 1, false), (effect.SavesPerMonth, effect.MonthsAdded, effect.DoesNotRunOutAnyMore));
        Assert.Equal((Month(10), Month(11)), (effect.RunsOutWithout, effect.RunsOutWith));
    }

    [Fact]
    public void A_cut_that_removes_the_end_does_not_run_out_any_more()
    {
        Cut[] cuts = [new(2, CutKind.Stops, null, Month(3))];

        var effect = Assert.Single(Effects(10000, 3000, [Line(1, 3000), Line(2, 1000)], cuts));

        Assert.Equal(1000m, effect.SavesPerMonth);
        Assert.True(effect.DoesNotRunOutAnyMore);
        Assert.Null(effect.MonthsAdded);
    }

    [Fact]
    public void A_cut_that_costs_more_and_brings_an_end_has_no_number_of_months()
    {
        Cut[] cuts = [new(1, CutKind.Cheaper, 3500, January)];

        var effect = Assert.Single(Effects(10000, 3000, [Line(1, 3000)], cuts));

        Assert.Equal((-500m, null, false), (effect.SavesPerMonth, effect.MonthsAdded, effect.DoesNotRunOutAnyMore));
    }

    [Fact]
    public void Each_effect_leaves_out_only_its_own_cut()
    {
        BudgetLine[] lines = [Line(1, 2500), Line(2, 500), Line(3, 500)];
        Cut[] cuts = [new(2, CutKind.Stops, null, January), new(3, CutKind.Cheaper, 300, January)];

        var effects = Effects(10000, 2000, lines, cuts);

        Assert.Equal(cuts, effects.Select(effect => effect.Cut));
        Assert.Equal([500m, 200m], effects.Select(effect => effect.SavesPerMonth));
        Assert.Equal([5, 2], effects.Select(effect => effect.MonthsAdded));
    }

    [Fact]
    public void A_saving_line_that_goes_by_default_is_a_cut_with_its_own_effect()
    {
        BudgetLine[] lines = [Line(1, 3000), Line(2, 200) with { Kind = LineKind.Saving }];

        var effect = Assert.Single(Effects(10000, 2000, lines, []));

        Assert.Equal((2L, 200m), (effect.Cut.LineId, effect.SavesPerMonth));
        Assert.Equal((Month(9), Month(11)), (effect.RunsOutWithout, effect.RunsOutWith));
    }

    [Fact]
    public void The_phases_together_cover_each_month_once_and_change_with_income_or_costs()
    {
        IncomePeriod[] incomes =
        [
            new("Sam", "Salary", 3000, January, new DateOnly(2026, 3, 31)),
            new("Sam", "Benefit", 2000, Month(4), new DateOnly(2026, 12, 31)),
            new("Robin", "Salary", 2500, January, null),
        ];
        BudgetLine[] lines = [Line(1, 100)];
        Cut[] cuts = [new(1, CutKind.Stops, null, Month(6))];
        var runway = Runways.Make(January, incomes, [], new Savings(0, 0), lines, cuts);

        var phases = Runways.Phases(runway, ["Robin", "Sam"], incomes, lines, cuts);

        Assert.Equal([Month(1), Month(4), Month(6), Month(13)], phases.Select(phase => phase.From));
        var covered = phases.SelectMany(phase => Enumerable.Range(0, 60)
            .Select(index => phase.From.AddMonths(index))
            .TakeWhile(month => month <= phase.UpTo));
        Assert.Equal(runway.Months.Select(month => month.Month), covered);
        Assert.Equal([3000m, 2000m, 2000m, 0m], phases.Select(phase => phase.Incomes[1].PerMonth));
    }

    private static IReadOnlyList<CutEffect> Effects(int savings, int salary, BudgetLine[] lines, Cut[] cuts) =>
        Runways.Effects(January, [Salary(salary)], [], new Savings(savings, 0), lines, cuts);

    private static DateOnly Month(int number) => January.AddMonths(number - 1);

    private static IncomePeriod Salary(decimal perMonth) => new("Sam", "Salary", perMonth, January, null);

    private static BudgetLine Line(long id, decimal amount) =>
        new(id, BudgetView.Joint, "Home", $"Line {id}", null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Monthly, null)], null);
}
