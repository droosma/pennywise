namespace Pennywise.Core.Tests;

public sealed class MetersTests
{
    private static readonly DateOnly Start = new(2027, 1, 1);

    private static Reading At(int days, decimal value, bool newMeter = false) =>
        new(1, Start.AddDays(days), value, newMeter);

    [Fact]
    public void A_year_between_two_readings_is_the_usage_of_that_year()
    {
        var usage = Meters.Usage([new Reading(1, Start, 1000), new Reading(1, Start.AddYears(1), 2095)])!;

        Assert.Equal((1095m, true, (decimal?)1095m), (usage.Used, usage.FullYear, usage.PerYear));
        Assert.Equal(3m, usage.Used / (usage.Until.DayNumber - usage.From.DayNumber));
    }

    [Fact]
    public void The_last_12_months_are_counted_between_readings_in_proportion_to_the_days()
    {
        var usage = Meters.Usage([At(0, 0), At(200, 200), At(500, 1100)])!;

        Assert.Equal((Start.AddDays(134), Start.AddDays(500), 966m), (usage.From, usage.Until, usage.Used));
    }

    [Fact]
    public void A_new_meter_that_starts_at_0_lets_the_usage_go_on()
    {
        var usage = Meters.Usage([At(0, 5000), At(100, 5300), At(101, 0, newMeter: true), At(200, 297)])!;

        Assert.Equal(597m, usage.Used);
    }

    [Fact]
    public void With_30_days_of_readings_there_is_no_expectation()
    {
        var usage = Meters.Usage([At(0, 100), At(30, 190)])!;

        Assert.Equal((90m, false, (decimal?)null), (usage.Used, usage.FullYear, usage.PerYear));
    }

    [Fact]
    public void From_90_days_on_the_year_is_expected_at_the_same_rate()
    {
        Assert.Null(Meters.Usage([At(0, 0), At(89, 178)])!.PerYear);
        Assert.Equal(730m, Meters.Usage([At(0, 0), At(90, 180)])!.PerYear);
    }

    [Fact]
    public void Of_two_readings_on_one_day_the_last_one_counts()
    {
        Reading[] readings = [At(0, 100), At(10, 900), At(10, 200)];

        Assert.Equal(100m, Meters.Usage(readings)!.Used);
        Assert.Equal([100m, 200m], Meters.Counting(readings).Select(reading => reading.Value));
    }

    [Fact]
    public void One_reading_gives_no_usage() => Assert.Null(Meters.Usage([At(0, 100)]));

    [Fact]
    public void The_difference_of_two_meters_counts_the_days_that_both_have()
    {
        var usage = Meters.Usage([At(0, 0), At(200, 2000)], [At(100, 0), At(300, 400)])!;

        Assert.Equal((Start.AddDays(100), Start.AddDays(200), 800m), (usage.From, usage.Until, usage.Used));
    }

    [Theory]
    [InlineData(1210, 1100, false)]
    [InlineData(1211, 1100, true)]
    [InlineData(989, 1100, true)]
    [InlineData(1, 0, true)]
    public void An_expectation_differs_when_it_is_more_than_10_percent_off(int expected, int quantity, bool differs) =>
        Assert.Equal(differs, Meters.Differs(expected, quantity));

    [Fact]
    public void A_lower_reading_is_a_fall_unless_the_meter_is_new()
    {
        Reading[] readings = [At(0, 100)];

        Assert.Equal(At(0, 100), Meters.FallAt(readings, At(5, 40))!.Earlier);
        Assert.Null(Meters.FallAt(readings, At(5, 40, newMeter: true)));
        Assert.Equal(At(0, 100), Meters.FallAt(readings, At(-5, 140))!.Later);
        Assert.Null(Meters.FallAt([At(0, 100), At(5, 900)], At(5, 150)));
    }

    [Theory]
    [InlineData("Gas", true)]
    [InlineData("Solar panels", true)]
    [InlineData("Water", false)]
    public void Gas_and_panels_depend_on_the_season(string name, bool seasonal) =>
        Assert.Equal(seasonal, Meters.Seasonal(name));

    [Fact]
    public void A_file_gives_its_rows_and_an_error_for_each_wrong_line()
    {
        var read = MeterCsv.Read(
            "date;meter;reading\n2027-01-01;Gas;10\n\n02-01-2027;Gas;11\nsoon;Gas;1\n2027-01-03;Gas;x\n2027-01-04;Gas\n2028-01-01;Gas;1\n",
            field => decimal.TryParse(field, out var number) ? number : null, new DateOnly(2027, 6, 1));

        Assert.Equal([new MeterRow(2, Start, "Gas", 10), new MeterRow(4, Start.AddDays(1), "Gas", 11)], read.Rows);
        Assert.Equal([5, 6, 7, 8], read.Errors.Select(error => error.Row));
    }

    [Fact]
    public void A_file_without_the_column_names_is_refused() =>
        Assert.Equal(1, Assert.Single(MeterCsv.Read("2027-01-01;Gas;10", _ => 10, Start).Errors).Row);
}
