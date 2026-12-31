using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class SplitTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData("100.00", "33.33", "66.67")]
    [InlineData("-100.00", "-33.33", "-66.67")]
    [InlineData("0.01", "0", "0.01")]
    [InlineData("0", "0", "0")]
    public void A_payment_is_split_in_proportion_to_the_yearly_budget(string amount, string first, string second) =>
        Assert.Equal(
            [(1L, Number(first)), (2L, Number(second))],
            Split.ByBudget(Number(amount), [Line(2, 60m), Line(1, 30m)], Today));

    [Fact]
    public void A_monthly_line_counts_for_a_whole_year() =>
        Assert.Equal(
            [(1L, 80m), (2L, 20m)],
            Split.ByBudget(100m, [Line(1, 10m, Rhythm.Monthly), Line(2, 30m)], Today));

    [Fact]
    public void Lines_with_a_budget_of_nothing_are_split_evenly() =>
        Assert.Equal(
            [(1L, -3.33m), (2L, -3.33m), (3L, -3.34m)],
            Split.ByBudget(-10m, [Line(1, 0m), Line(2, 0m), Line(3, 0m)], Today));

    [Fact]
    public void A_refund_line_takes_its_share_of_the_money_that_comes_back() =>
        Assert.Equal(
            [(1L, 75m), (2L, 25m)],
            Split.ByBudget(100m, [Line(1, 300m, kind: LineKind.Refund), Line(2, 100m, kind: LineKind.Refund)], Today));

    [Fact]
    public void A_bill_line_and_a_refund_line_are_weighed_by_the_size_of_their_amount() =>
        Assert.Equal(
            [(1L, -75m), (2L, -25m)],
            Split.ByBudget(-100m, [Line(1, 300m), Line(2, 100m, kind: LineKind.Refund)], Today));

    [Fact]
    public void A_payment_before_the_start_of_one_line_is_split_over_both() =>
        Assert.Equal(
            [(1L, -75m), (2L, -25m)],
            Split.ByBudget(-100m, [Line(1, 300m), Since(2, (100m, Today))], Today.AddMonths(-6)));

    [Fact]
    public void A_payment_before_the_start_of_each_line_is_split_in_proportion_to_their_first_amounts() =>
        Assert.Equal(
            [(1L, -75m), (2L, -25m)],
            Split.ByBudget(-100m, [Since(1, (300m, Today.AddMonths(-1))), Since(2, (100m, Today))], Today.AddYears(-1)));

    [Fact]
    public void A_raise_later_does_not_change_the_split_of_a_payment_before_the_start()
    {
        BudgetLine[] lines = [Line(1, 100m), Since(2, (900m, Today), (100m, Today.AddMonths(-2)))];

        Assert.Equal([(1L, -50m), (2L, -50m)], Split.ByBudget(-100m, lines, Today.AddMonths(-3)));
        Assert.Equal([(1L, -10m), (2L, -90m)], Split.ByBudget(-100m, lines, Today));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void A_payment_after_the_stop_of_a_line_counts_its_last_amount(int daysAfter)
    {
        var stopped = Since(2, (100m, Today.AddYears(-2)), (300m, Today.AddYears(-1))) with { StoppedFrom = Today };

        Assert.Equal([(1L, -25m), (2L, -75m)], Split.ByBudget(-100m, [Line(1, 100m), stopped], Today.AddDays(daysAfter)));
    }

    [Fact]
    public void A_line_that_stopped_before_it_started_counts_its_first_amount() =>
        Assert.Equal(
            [(1L, -25m), (2L, -75m)],
            Split.ByBudget(-100m, [Line(1, 100m), Since(2, (300m, Today)) with { StoppedFrom = Today }], Today));

    [Fact]
    public void Without_a_line_there_is_nothing_to_split_over() =>
        Assert.Throws<ArgumentException>(() => Split.ByBudget(10m, [], Today));

    [Fact]
    public void The_parts_add_up_to_the_payment_to_the_cent_in_1000_random_cases()
    {
        var random = new Random(23);
        for (var round = 0; round < 1000; round++)
        {
            var amount = random.Next(-1_000_000, 1_000_001) / 100m;
            var lines = Enumerable.Range(1, random.Next(1, 9))
                .Select(id => Line(id,
                    random.Next(4) == 0 ? 0m : random.Next(1, 500_000) / 100m,
                    random.Next(3) == 0 ? Rhythm.EveryWeeks(random.Next(1, 9)) : Rhythm.EveryMonths(random.Next(1, 25))))
                .Select(line => random.Next(2) == 0 ? line : line with
                {
                    Versions = [line.Versions[0] with { From = Today.AddDays(random.Next(-100, 101)) }],
                    StoppedFrom = random.Next(3) == 0 ? Today.AddDays(random.Next(-100, 101)) : null,
                })
                .ToList();

            var parts = Split.ByBudget(amount, lines, Today);

            Assert.Equal(lines.Count, parts.Count);
            Assert.Equal(amount, parts.Sum(part => part.Amount));
            Assert.All(parts, part => Assert.Equal(Math.Round(part.Amount, 2), part.Amount));
            Assert.All(parts, part => Assert.True(part.Amount * amount >= 0));
        }
    }

    private static decimal Number(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static BudgetLine Since(long id, params (decimal Amount, DateOnly From)[] versions) =>
        Line(id, 0m) with
        {
            Versions = versions.Select(version => new AmountVersion(version.Amount, Rhythm.Yearly, version.From)).ToList(),
        };

    private static BudgetLine Line(long id, decimal amount, Rhythm? rhythm = null, LineKind kind = LineKind.Bill) =>
        new(id, "joint", "Huis", $"Regel {id}", null, kind, [new AmountVersion(amount, rhythm ?? Rhythm.Yearly, null)], null);
}
