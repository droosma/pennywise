namespace Pennywise.Core.Tests;

public class ForecastTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);
    private static readonly Account Bills = new(1, "NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");

    [Theory]
    [InlineData(2026, 12, 1)]
    [InlineData(2026, 12, 30)]
    [InlineData(2027, 2, 24)]
    [InlineData(2027, 2, 28)]
    public void With_exactly_what_must_stay_no_month_goes_below_the_buffer(int year, int month, int day)
    {
        var today = new DateOnly(year, month, day);
        var input = Sample() with
        {
            Lines =
            [
                Line(1, "Insurance", 100), Line(2, "Local taxes", 720), Line(3, "Water", 100, Rhythm.EveryMonths(3)),
                Line(4, "Road tax", 500), Line(5, "Cleaning", 40, Rhythm.EveryWeeks(4)), Line(6, "Licence", 130),
                Line(7, "Repairs", 700) with { Kind = LineKind.Reserve },
                Line(8, "Vegetables", 40, Rhythm.EveryWeeks(1)), Line(9, "Windows", 40, Rhythm.EveryWeeks(4)),
            ],
            Payments =
            [
                Paid(1, new(2026, 3, 15), 100), Paid(2, new(2026, 2, 24), 720), Paid(3, new(2026, 11, 10), 100),
                Paid(5, today.AddDays(-21), 40), Paid(8, today.AddDays(-7), 40), Paid(9, today.AddDays(-28), 40),
            ],
            DueMonths = new Dictionary<long, int> { [4] = 4 },
            ReserveStarts = new Dictionary<long, ReserveStart> { [7] = new(today, 100) },
        };
        var mustStay = Pots.Contents(input, today).MustStay;

        var months = Forecast(input with { Balance = CountedBalance.Typed(new Balance(1, today, mustStay, "user")) }, today);

        Assert.Equal(12, months.Count);
        Assert.All(months, forecast => Assert.Equal(0m, forecast.Missing));
    }

    [Fact]
    public void Too_little_gives_the_month_the_bill_and_what_is_missing()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Local taxes", 720)],
            Payments = [Paid(1, new(2026, 2, 24), 720)],
        };
        var mustStay = Pots.Contents(input, Today).MustStay;

        var lowest = Forecasts.Lowest(Forecast(input with { Balance = CountedBalance.Typed(new Balance(1, Today, mustStay - 200, "user")) }, Today))!;

        Assert.Equal((new DateOnly(2027, 2, 1), 200m), (lowest.Month, lowest.Missing));
        Assert.Equal("Local taxes", Assert.Single(lowest.Bills).Name);
        Assert.Equal((60m, 720m, 50m), (lowest.In, lowest.Out, lowest.Balance));
    }

    [Fact]
    public void A_line_that_keeps_saving_is_paid_in_each_month_until_it_stops()
    {
        var input = Sample() with
        {
            Lines =
            [
                Line(1, "Fuel", 30, Rhythm.Monthly) with { Kind = LineKind.Keep, StoppedFrom = new DateOnly(2027, 4, 1) },
            ],
            ReserveStarts = new Dictionary<long, ReserveStart> { [1] = new(Today, 50) },
        };

        var months = Forecast(input, Today).Take(6).ToList();

        Assert.Equal([0m, 30m, 30m, 30m, 0m, 0m], months.Select(month => month.In));
        Assert.Equal([300m, 330m, 360m, 390m, 250m, 250m], months.Select(month => month.MustStay));
        Assert.Equal([1000m, 1030m, 1060m, 1090m, 1090m, 1090m], months.Select(month => month.Balance));
    }

    [Fact]
    public void Two_yearly_bills_in_one_month_are_both_named()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Insurance", 600), Line(2, "Local taxes", 720)],
            Payments = [Paid(1, new(2026, 2, 5), 600), Paid(2, new(2026, 2, 24), 720)],
        };

        var lowest = Forecasts.Lowest(Forecast(input, Today))!;

        Assert.Equal(["Local taxes", "Insurance"], lowest.Bills.Select(bill => bill.Name));
        Assert.Equal(1320m, lowest.Out);
    }

    [Fact]
    public void A_late_bill_is_in_the_first_month_and_comes_again_a_year_later()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Insurance", 600)],
            Payments = [Paid(1, new(2025, 11, 1), 600)],
        };

        var months = Forecast(input, Today);

        Assert.Equal(600m, months[0].Out);
        Assert.All(months.Skip(1), month => Assert.Equal((50m, 0m), (month.In, month.Out)));
    }

    [Fact]
    public void A_quarterly_bill_comes_back_within_the_year_with_its_new_amount()
    {
        var input = Sample() with
        {
            Lines =
            [
                Line(1, "Water", 100) with
                {
                    Versions =
                    [
                        new AmountVersion(100, Rhythm.EveryMonths(3), null),
                        new AmountVersion(130, Rhythm.EveryMonths(3), new(2027, 5, 1)),
                    ],
                },
            ],
            Payments = [Paid(1, new(2026, 11, 10), 100)],
        };

        var months = Forecast(input, Today);

        Assert.Equal(
            [
                (new DateOnly(2027, 2, 1), 100m), (new DateOnly(2027, 5, 1), 130m),
                (new DateOnly(2027, 8, 1), 130m), (new DateOnly(2027, 11, 1), 130m),
            ],
            months.Where(month => month.Out > 0).Select(month => (month.Month, month.Out)));
    }

    [Fact]
    public void A_reserve_that_stops_no_longer_has_to_stay()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Repairs", 600) with { Kind = LineKind.Reserve, StoppedFrom = new(2027, 5, 15) }],
            ReserveStarts = new Dictionary<long, ReserveStart> { [1] = new(Today, 500) },
        };

        var months = Forecast(input, Today);

        Assert.Equal((new DateOnly(2027, 5, 1), 850m), (months[5].Month, months[5].MustStay));
        Assert.All(months.Skip(6), month => Assert.Equal(250m, month.MustStay));
    }

    [Fact]
    public void A_line_that_stops_in_May_has_no_bill_in_June()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Insurance", 600) with { StoppedFrom = new(2027, 5, 15) }],
            Payments = [Paid(1, new(2026, 6, 10), 600)],
        };

        var months = Forecast(input, Today);

        Assert.All(months, month => Assert.Empty(month.Bills));
        Assert.Equal(0m, months.Single(month => month.Month == new DateOnly(2027, 6, 1)).In);
    }

    [Fact]
    public void Monthly_bills_are_not_in_the_forecast_and_a_reserve_fills_without_being_spent()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Internet", 40, Rhythm.Monthly), Line(2, "Repairs", 600) with { Kind = LineKind.Reserve }],
            ReserveStarts = new Dictionary<long, ReserveStart> { [2] = new(Today, 500) },
        };

        var months = Forecast(input, Today);

        Assert.Equal([0m, 50m, 50m, 0m], months.Take(4).Select(month => month.In));
        Assert.All(months, month => Assert.Equal(0m, month.Out));
        Assert.Equal((1100m, 850m), (months[^1].Balance, months[^1].MustStay));
    }

    [Fact]
    public void A_bill_without_a_known_month_stays_in_full_all_year()
    {
        var input = Sample() with { Lines = [Line(1, "Licence", 130)] };

        var months = Forecast(input, Today);

        Assert.All(months, month => Assert.Equal((0m, 0m, 380m), (month.In, month.Out, month.MustStay)));
    }

    [Theory]
    [InlineData(2026, 11, 10, 40, 30)]
    [InlineData(2026, 11, 3, 80, 70)]
    public void A_bill_in_weeks_takes_each_payment_still_due_this_month(int year, int month, int day, int due, int missing)
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Cleaning", 40, Rhythm.EveryWeeks(4))],
            Payments = [Paid(1, new(year, month, day), 40)],
            Balance = CountedBalance.Typed(new Balance(1, Today, 260, "user")),
        };

        var first = Forecast(input, Today)[0];

        Assert.Equal((0m, (decimal)due, (decimal)missing), (first.In, first.Out, first.Missing));
        Assert.Equal(new ForecastBill(1, "Cleaning", due), Assert.Single(first.Bills));
    }

    [Fact]
    public void Without_a_shortage_the_lowest_month_has_the_least_money()
    {
        var input = Sample() with
        {
            Lines =
            [
                Line(1, "Insurance", 600), Line(2, "Local taxes", 660),
                Line(3, "Repairs", 600) with { Kind = LineKind.Reserve },
            ],
            Payments = [Paid(1, new(2026, 2, 5), 600), Paid(2, new(2026, 8, 5), 660)],
            ReserveStarts = new Dictionary<long, ReserveStart> { [3] = new(Today, 0) },
            Balance = CountedBalance.Typed(new Balance(1, Today, 2000, "user")),
        };

        var lowest = Forecasts.Lowest(Forecast(input, Today))!;

        Assert.Equal((new DateOnly(2027, 2, 1), 1710m, 0m), (lowest.Month, lowest.Balance, lowest.Missing));
    }

    [Fact]
    public void A_shortage_keeps_the_name_of_a_bill_without_a_known_month()
    {
        var input = Sample() with
        {
            Lines = [Line(1, "Licence", 130)],
            Balance = CountedBalance.Typed(new Balance(1, Today, 300, "user")),
        };

        var lowest = Forecasts.Lowest(Forecast(input, Today))!;

        Assert.Equal(80m, lowest.Missing);
        Assert.Equal(new ForecastBill(1, "Licence", 130), Assert.Single(lowest.Unscheduled));
    }

    [Fact]
    public void Without_a_balance_there_is_no_forecast()
    {
        Assert.Empty(Forecast(Sample() with { Balance = null }, Today));
    }

    private static IReadOnlyList<ForecastMonth> Forecast(PotInput input, DateOnly today)
    {
        var reserves = Reserves.States(input.Lines, input.Payments,
            input.ReserveStarts.ToLookup(start => start.Key, start => start.Value), true, today);
        return Forecasts.Next12(Pots.Contents(input, today), input.Lines, new DepositInput(reserves), today);
    }

    private static PotInput Sample() => new(
        Bills, CountedBalance.Typed(new Balance(1, Today, 1000, "user")), 250, [], [], new Dictionary<long, int>(),
        new Dictionary<long, ReserveStart>(), 0);

    private static BudgetLine Line(long id, string name, decimal amount, Rhythm? rhythm = null) =>
        new(id, "joint", "Home", name, null, LineKind.Bill, [new AmountVersion(amount, rhythm ?? Rhythm.Yearly, null)], null);

    private static Payment Paid(long line, DateOnly date, decimal amount) => new(
        date.DayNumber, 1,
        new BankTransaction(Bills.Number, $"{line}-{date:yyyyMMdd}", date, -amount, "NL00TEST0000000001", "Sample shop",
            "Transfer", "Sample", null, null),
        [new PlacedPart(-amount, line, null, null, "user", null)]);
}
