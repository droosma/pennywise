using System.Globalization;
using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class SharesTests
{
    private static readonly DateOnly June30 = new(2026, 6, 30);
    private static readonly DateOnly July1 = new(2026, 7, 1);

    [Fact]
    public void The_costs_are_divided_in_proportion_to_the_incomes() =>
        Assert.Equal(
            [new Share("first", 0.6m, 600m), new Share("second", 0.4m, 400m)],
            Shares.Divide(1000m, [Income("first", 3000), Income("second", 2000)], July1));

    [Fact]
    public void The_cent_that_is_left_goes_to_one_person()
    {
        var shares = Shares.Divide(100m, [Income("first", 2000), Income("second", 2000), Income("third", 2000)], July1);

        Assert.Equal([33.33m, 33.33m, 33.34m], shares.Select(share => share.PerMonth));
    }

    [Fact]
    public void The_order_of_the_incomes_does_not_change_what_a_person_pays() =>
        Assert.Equal(
            Shares.Divide(100.01m, [Income("first", 2000), Income("second", 2000)], July1),
            Shares.Divide(100.01m, [Income("second", 2000), Income("first", 2000)], July1));

    [Theory]
    [InlineData("0", "1", "1")]
    [InlineData("0.01", "1", "1")]
    [InlineData("0.02", "1", "1", "1")]
    [InlineData("0.05", "1", "1", "1", "1", "1", "1", "1")]
    [InlineData("100.005", "1", "1", "1")]
    [InlineData("1234.56", "3217.89", "2109.43")]
    [InlineData("999.999999", "1", "2", "4")]
    [InlineData("-100", "1", "1", "1")]
    public void The_parts_add_up_to_the_rounded_amount(string perMonth, params string[] amounts)
    {
        var amount = Number(perMonth);
        var incomes = amounts.Select((income, index) => Income($"person{index}", Number(income))).ToList();

        var shares = Shares.Divide(amount, incomes, July1);

        Assert.Equal(Math.Round(amount, 2, MidpointRounding.AwayFromZero), shares.Sum(share => share.PerMonth));
        Assert.All(shares, share => Assert.Equal(Math.Round(share.PerMonth, 2), share.PerMonth));
        Assert.All(shares, share => Assert.InRange(share.PerMonth - amount * share.Fraction, -0.01m, 0.01m));
    }

    [Fact]
    public void One_income_pays_everything() =>
        Assert.Equal([new Share("first", 1m, 812.35m)], Shares.Divide(812.345m, [Income("first", 3000)], July1));

    [Fact]
    public void Without_an_income_there_are_no_shares()
    {
        Assert.Empty(Shares.Divide(100m, [], July1));
        Assert.Empty(Shares.Divide(100m, [Income("first", 0), Income("second", 0)], July1));
        Assert.Empty(Shares.Divide(100m, [Income("first", 3000, July1)], June30));
    }

    [Fact]
    public void A_changed_income_counts_from_its_start_date()
    {
        Income[] incomes = [Income("first", 3000, July1), Income("first", 2000), Income("second", 2000)];

        Assert.Equal([500m, 500m], Shares.Divide(1000m, incomes, June30).Select(share => share.PerMonth));
        Assert.Equal([600m, 400m], Shares.Divide(1000m, incomes, July1).Select(share => share.PerMonth));
    }

    [Fact]
    public void Of_two_incomes_from_the_same_date_the_one_added_last_counts()
    {
        Income[] incomes = [Income("first", 9000, July1), Income("first", 3000, July1), Income("second", 2000)];

        Assert.Equal([600m, 400m], Shares.Divide(1000m, incomes, July1).Select(share => share.PerMonth));
    }

    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    private static Income Income(string owner, decimal amount, DateOnly? from = null) => new(owner, amount, from);
}
