using System.Globalization;
using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class ReservesTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    [Fact]
    public void From_nothing_it_is_full_after_twelve_months_and_then_stays()
    {
        var line = Reserve(240);

        Assert.All(Enumerable.Range(0, 12), month => Assert.Equal(
            new ReserveState(month * 20, 240, 20, null, 0),
            Reserves.On(line, Start, 0, [], Start.AddMonths(month))));
        Assert.All(Enumerable.Range(12, 37), month => Assert.Equal(
            new ReserveState(240, 240, 0, new DateOnly(2027, 1, 1), 0),
            Reserves.On(line, Start, 0, [], Start.AddMonths(month))));
    }

    [Theory]
    [InlineData("2026-05-09", 240, 0, "2026-01-01")]
    [InlineData("2026-05-10", 150, 20, null)]
    [InlineData("2026-05-11", 150, 20, null)]
    [InlineData("2026-06-01", 170, 20, null)]
    [InlineData("2026-09-30", 230, 20, null)]
    [InlineData("2026-10-01", 240, 0, "2026-10-01")]
    public void After_a_payment_it_fills_again_from_the_next_month(string date, int balance, int perMonth, string? fullOn)
    {
        var state = Reserves.On(Reserve(240), Start, 240, [(new DateOnly(2026, 5, 10), 90)], Date(date));

        Assert.Equal(new ReserveState(balance, 240, perMonth, fullOn is null ? null : Date(fullOn), 0), state);
    }

    [Theory]
    [InlineData("2026-06-30", 240, 240, 0)]
    [InlineData("2026-07-01", 265, 300, 25)]
    [InlineData("2026-08-31", 290, 300, 25)]
    [InlineData("2026-09-01", 300, 300, 0)]
    public void A_higher_target_builds_up_to_the_new_target(string date, int balance, int target, int perMonth)
    {
        var line = Reserve(240, new AmountVersion(300, Rhythm.Yearly, new DateOnly(2026, 7, 1)));

        var state = Reserves.On(line, Start, 240, [], Date(date));

        Assert.Equal((balance, target, perMonth), (state.Balance, state.Target, state.PerMonth));
    }

    [Fact]
    public void A_lower_target_keeps_what_is_there_and_the_rest_is_extra()
    {
        var line = Reserve(240, new AmountVersion(180, Rhythm.Yearly, new DateOnly(2026, 7, 1)));

        Assert.Equal(new ReserveState(240, 180, 0, Start, 0, 60), Reserves.On(line, Start, 240, [], new DateOnly(2026, 7, 1)));
    }

    [Fact]
    public void What_is_there_stays_when_the_amount_goes_down_and_up_again()
    {
        var line = Reserve(240,
            new AmountVersion(180, Rhythm.Yearly, new DateOnly(2026, 7, 2)),
            new AmountVersion(240, Rhythm.Yearly, new DateOnly(2026, 7, 3)));

        Assert.Equal(240m, Reserves.On(line, Start, 240, [], new DateOnly(2026, 7, 3)).Balance);
    }

    [Fact]
    public void Paying_more_than_it_holds_empties_it_and_gives_the_shortage()
    {
        var state = Reserves.On(Reserve(240), Start, 240, [(Start.AddDays(9), 300)], Start.AddDays(9));

        Assert.Equal(new ReserveState(0, 240, 20, null, 60), state);
    }

    [Fact]
    public void Two_payments_on_one_day_give_one_shortage()
    {
        var state = Reserves.On(Reserve(240), Start, 240, [(Start, 200), (Start, 100)], Start);

        Assert.Equal((0m, 60m), (state.Balance, state.Shortage));
    }

    [Fact]
    public void The_shortage_is_that_of_the_last_payment()
    {
        var state = Reserves.On(Reserve(240), Start, 240, [(Start, 300), (Start.AddMonths(2), 10)], Start.AddMonths(2));

        Assert.Equal((30m, 0m), (state.Balance, state.Shortage));
    }

    [Theory]
    [InlineData(30, 180)]
    [InlineData(500, 240)]
    public void Money_that_comes_back_raises_the_balance_at_most_to_the_target(int back, int balance)
    {
        var spent = new[] { (Start.AddDays(1), 90m), (Start.AddDays(2), -back) };

        Assert.Equal(balance, Reserves.On(Reserve(240), Start, 240, spent, Start.AddDays(2)).Balance);
    }

    [Fact]
    public void Started_with_a_year_set_aside_it_is_full_from_the_first_day() =>
        Assert.Equal(new ReserveState(240, 240, 0, Start, 0), Reserves.On(Reserve(240), Start, 240, [], Start));

    [Theory]
    [InlineData(100, 12)]
    [InlineData(200, 12)]
    [InlineData(100, 7)]
    public void An_amount_that_does_not_divide_by_twelve_is_full_after_twelve_months(int amount, int months)
    {
        var line = Reserve(amount) with { Versions = [new AmountVersion(amount, Rhythm.EveryMonths(months), null)] };

        var state = Reserves.On(line, Start, 0, [], Start.AddYears(1));

        Assert.Equal((state.Target, 0m, (DateOnly?)Start.AddYears(1)), (state.Balance, state.PerMonth, state.FullOn));
    }

    [Fact]
    public void Paying_exactly_what_was_built_up_gives_no_shortage()
    {
        var state = Reserves.On(Reserve(100), Start, 0, [(Start.AddMonths(3), 25)], Start.AddMonths(3));

        Assert.Equal((0m, 0m), (state.Balance, state.Shortage));
    }

    [Fact]
    public void Nothing_is_added_above_the_target()
    {
        var line = Reserve(100,
            new AmountVersion(50, Rhythm.Yearly, new DateOnly(2026, 8, 15)),
            new AmountVersion(70, Rhythm.EveryWeeks(6), new DateOnly(2027, 3, 1)));
        var spent = new[] { (new DateOnly(2026, 4, 3), 60m), (new DateOnly(2027, 5, 5), -1000m) };

        Assert.All(Enumerable.Range(1, 800), day =>
        {
            var before = Reserves.On(line, Start, 500, spent, Start.AddDays(day - 1));
            var state = Reserves.On(line, Start, 500, spent, Start.AddDays(day));
            Assert.InRange(state.Balance, 0m, Math.Max(before.Balance, state.Target));
        });
    }

    [Fact]
    public void A_stopped_reserve_holds_nothing()
    {
        var line = Reserve(240) with { StoppedFrom = new DateOnly(2026, 7, 1) };

        Assert.Equal(new ReserveState(0, 0, 0, null, 0), Reserves.On(line, Start, 240, [], new DateOnly(2026, 7, 1)));
    }

    [Theory]
    [InlineData("2026-06-30", 100, 0)]
    [InlineData("2026-07-01", 120, 20)]
    public void Before_the_line_starts_it_keeps_what_was_set_aside(string date, int balance, int perMonth)
    {
        var line = Reserve(240) with { Versions = [new AmountVersion(240, Rhythm.Yearly, new DateOnly(2026, 7, 1))] };

        var state = Reserves.On(line, Start, 100, [], Date(date));

        Assert.Equal((balance, perMonth), (state.Balance, state.PerMonth));
    }

    [Theory]
    [InlineData(LineKind.Bill)]
    [InlineData(LineKind.Saving)]
    [InlineData(LineKind.Refund)]
    public void A_line_that_is_not_a_reserve_holds_nothing(LineKind kind) =>
        Assert.Equal(new ReserveState(0, 0, 0, null, 0), Reserves.On(Reserve(240) with { Kind = kind }, Start, 240, [], Start));

    private static DateOnly Date(string text) => DateOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static BudgetLine Reserve(decimal amount, params AmountVersion[] later) =>
        new(8, "joint", "Home", "Pest control", null, LineKind.Reserve, [new AmountVersion(amount, Rhythm.Yearly, null), .. later], null);

    [Theory]
    [InlineData(null, "200.00")]
    [InlineData("2027-02-01", "200.00")]
    public void A_full_year_in_whole_cents_also_for_a_reserve_that_starts_later(string? from, string expected)
    {
        var line = new BudgetLine(1, "joint", "Wonen", "Ongedierte", null, LineKind.Reserve,
            [new AmountVersion(200m, Rhythm.Yearly, from is null ? null : DateOnly.Parse(from, CultureInfo.InvariantCulture))], null);

        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Reserves.FullYear(line, new DateOnly(2026, 12, 29)));
    }

    [Fact]
    public void A_full_year_of_an_amount_in_weeks_is_cut_to_whole_cents()
    {
        var line = new BudgetLine(1, "joint", "Wonen", "Ongedierte", null, LineKind.Reserve,
            [new AmountVersion(10m, Rhythm.EveryWeeks(6), null)], null);

        Assert.Equal(86.96m, Reserves.FullYear(line, new DateOnly(2026, 12, 29)));
    }
}
