using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class SavedForTests
{
    private static readonly DateOnly Start = new(2027, 1, 2);

    private static BudgetLine Line(LineKind kind, decimal amount, int months, string owner = "joint", DateOnly? from = null,
        params AmountVersion[] later) =>
        new(1, owner, "Looks", "Coat", null, kind,
            [new AmountVersion(amount, Rhythm.EveryMonths(months), from), .. later], null);

    private static ReserveState On(BudgetLine line, decimal there, DateOnly date, params (DateOnly, decimal)[] spent) =>
        Reserves.On(line, Start, there, spent, date);

    [Fact]
    public void A_line_of_five_years_saves_a_sixtieth_per_month_and_stops_when_its_amount_is_there()
    {
        var line = Line(LineKind.Reserve, 600, 60);

        var first = On(line, 0, new DateOnly(2027, 2, 1));
        var last = On(line, 0, new DateOnly(2031, 12, 1));
        var after = On(line, 0, new DateOnly(2033, 1, 1));

        Assert.Equal((600m, 10m, 10m), (first.Target, first.Balance, first.PerMonth));
        Assert.Equal((590m, 10m), (last.Balance, last.PerMonth));
        Assert.Equal((600m, 0m, 0m), (after.Balance, after.PerMonth, after.Extra));
    }

    [Theory]
    [InlineData(700, 200, 0)]
    [InlineData(900, 0, 0)]
    [InlineData(1000, 0, 100)]
    public void After_a_purchase_it_saves_until_it_is_full_again(int paid, int left, int shortage)
    {
        var line = Line(LineKind.Reserve, 900, 72);
        var full = new DateOnly(2029, 8, 1);
        Assert.Equal(900m, On(line, 520, full).Balance);
        Assert.NotEqual(900m, On(line, 520, full.AddMonths(-1)).Balance);

        var bought = On(line, 520, full.AddDays(1), (full.AddDays(1), paid));
        var again = On(line, 520, full.AddYears(7), (full.AddDays(1), paid));

        Assert.Equal((left, shortage), (bought.Balance, bought.Shortage));
        Assert.Equal((900m, 0m), (again.Balance, again.PerMonth));
    }

    [Fact]
    public void A_line_that_keeps_saving_shows_what_is_extra_and_a_purchase_takes_it_first()
    {
        var line = Line(LineKind.Keep, 15, 3);

        var year = On(line, 0, new DateOnly(2028, 1, 1));
        var more = On(line, 0, new DateOnly(2028, 2, 1));
        var bought = On(line, 82.50m, Start, (Start, 20));

        Assert.Equal((60m, 60m, 0m), (year.Target, year.Balance, year.Extra));
        Assert.Equal((65m, 5m, 5m), (more.Balance, more.Extra, more.PerMonth));
        Assert.Equal((62.50m, 2.50m, 0m), (bought.Balance, bought.Extra, bought.Shortage));
    }

    [Theory]
    [InlineData(LineKind.Reserve, 360, 48, 400, 40, 0)]
    [InlineData(LineKind.Keep, 360, 48, 400, 40, 7.5)]
    [InlineData(LineKind.Reserve, 300, 48, 360, 60, 0)]
    [InlineData(LineKind.Reserve, 500, 48, 360, 0, 10.416667)]
    [InlineData(LineKind.Reserve, 360, 12, 360, 0, 0)]
    public void Another_answer_amount_or_period_keeps_what_is_there(
        LineKind kind, int amount, int months, int there, int extra, double perMonth)
    {
        var state = On(Line(kind, amount, months), there, Start);

        Assert.Equal((there, extra, (decimal)perMonth), (state.Balance, state.Extra, Math.Round(state.PerMonth, 6)));
    }

    [Fact]
    public void It_says_the_month_in_which_there_is_enough()
    {
        var line = Line(LineKind.Reserve, 900, 72);

        var state = On(line, 520, Start);
        var household = new HouseholdMonths(20);

        Assert.Equal(new DateOnly(2029, 8, 1), Reserves.EnoughOn(line, state, Start));
        Assert.Equal(new DateOnly(2029, 8, 1), Reserves.EnoughOn(line, Reserves.On(line, Start, 520, [], Start, household), Start, household));
        Assert.Null(Reserves.EnoughOn(line, On(line, 900, Start), Start));
    }

    [Fact]
    public void A_line_that_starts_later_counts_from_its_start()
    {
        var line = Line(LineKind.Keep, 120, 12, from: new DateOnly(2027, 6, 1));

        var before = On(line, 0, new DateOnly(2027, 5, 31));

        Assert.Equal((0m, 0m), (before.Balance, before.PerMonth));
        Assert.Equal(new DateOnly(2028, 5, 1), Reserves.EnoughOn(line, before, new DateOnly(2027, 5, 31)));
        Assert.Equal(10m, On(line, 0, new DateOnly(2027, 6, 1)).Balance);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 5)]
    [InlineData(1, 6)]
    public void A_line_that_starts_during_a_month_has_enough_one_month_later(int day, int seen)
    {
        var line = Line(LineKind.Keep, 120, 12, from: new DateOnly(2027, 6, 15));
        var date = new DateOnly(2027, seen, day + 1);

        var enough = Reserves.EnoughOn(line, On(line, 0, date), date);

        Assert.Equal(new DateOnly(2028, 6, 1), enough);
        Assert.Equal(120m, On(line, 0, new DateOnly(2028, 6, 1)).Balance);
        Assert.Equal(110m, On(line, 0, new DateOnly(2028, 5, 31)).Balance);
    }

    [Theory]
    [InlineData(LineKind.Reserve, 250, 10, 260)]
    [InlineData(LineKind.Reserve, 150, -10, 140)]
    [InlineData(LineKind.Reserve, 400, -10, 400)]
    [InlineData(LineKind.Keep, 400, -10, 390)]
    [InlineData(LineKind.Reserve, 5, -10, -5)]
    public void What_is_there_now_stays_when_something_was_paid_or_returned_today(
        LineKind kind, int there, int paid, int start)
    {
        var line = Line(kind, 360, 48);

        var stored = Reserves.StartFor(line, there, paid, Start);

        Assert.Equal(start, stored);
        Assert.Equal(there, On(line, stored, Start, (Start, paid)).Balance);
    }

    [Fact]
    public void With_another_start_day_a_month_counts_on_the_day_it_starts()
    {
        var line = Line(LineKind.Keep, 120, 12);
        var household = new HouseholdMonths(20);

        var state = Reserves.On(line, Start, 0, [], new DateOnly(2027, 1, 20), household);

        Assert.Equal(10m, state.Balance);
    }

    [Fact]
    public void A_personal_line_has_a_state_only_when_somebody_said_what_is_there()
    {
        var personal = Line(LineKind.Reserve, 120, 12, "Sam");
        var joint = Line(LineKind.Reserve, 120, 12, "Sam") with { Id = 2, ThroughJoint = true };
        var none = Array.Empty<(long, ReserveStart)>().ToLookup(start => start.Item1, start => start.Item2);
        var typed = new[] { (1L, new ReserveStart(Start, 120m)) }.ToLookup(start => start.Item1, start => start.Item2);

        var without = Reserves.States([personal, joint], [], none, true, Start);
        var with = Reserves.States([personal], [], typed, true, Start.AddDays(-3));

        Assert.Equal([2L], without.Keys);
        Assert.Equal((120m, 0m), (with[1].Balance, with[1].PerMonth));
        Assert.Empty(Deposits.Own(Start, [personal], with));
    }

    [Theory]
    [InlineData(100, 7, 0)]
    [InlineData(70, 0, 6)]
    public void A_full_goal_that_is_not_whole_cents_has_nothing_extra(int amount, int months, int weeks)
    {
        var rhythm = weeks > 0 ? Rhythm.EveryWeeks(weeks) : Rhythm.EveryMonths(months);
        var line = new BudgetLine(1, "joint", "Home", "Filters", null, LineKind.Reserve,
            [new AmountVersion(amount, rhythm, null)], null);

        var state = On(line, Math.Floor(line.Goal(Start) * 100) / 100, Start);

        Assert.Equal((state.Target, 0m), (state.Balance, state.Extra));
    }

    [Fact]
    public void A_line_below_zero_does_not_lower_what_must_stay()
    {
        var line = Line(LineKind.Keep, 45, 1);
        var starts = new Dictionary<long, ReserveStart> { [1] = new(Start, -32.40m) };

        var pot = Pots.Contents(new PotInput(new Account(1, "NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint"),
            CountedBalance.Typed(new Balance(1, Start, 100, "Sam")), 0, [line], [], new Dictionary<long, int>(), starts, 0), Start);

        Assert.Equal((0m, 0m, 100m), (pot.ReservesHeld, pot.MustStay, pot.NoPurpose));
        Assert.Equal(-32.40m, Assert.Single(pot.ReserveLines).Held);
    }

    [Fact]
    public void Extra_is_a_part_of_its_own_in_the_pot()
    {
        var line = Line(LineKind.Keep, 15, 3);
        var starts = new Dictionary<long, ReserveStart> { [1] = new(Start, 82.50m) };

        var pot = Pots.Contents(new PotInput(new Account(1, "NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint"),
            CountedBalance.Typed(new Balance(1, Start, 100, "Sam")), 0, [line], [], new Dictionary<long, int>(), starts, 0), Start);

        Assert.Equal((60m, 22.50m, 17.50m, 82.50m), (pot.ReservesHeld, pot.Extra, pot.NoPurpose, pot.MustStay));
    }
}
