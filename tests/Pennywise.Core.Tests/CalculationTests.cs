using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class CalculationTests
{
    private const string Kilometres = "Kilometres a year";

    private static CalcRow Row(CalcKind kind, decimal price, decimal? quantity = null, decimal? perUnit = null,
        string block = "Costs", string? shared = null) =>
        new(block, kind.ToString(), null, kind, price, quantity, null, perUnit, shared);

    private static Calculation Of(params CalcRow[] rows) => new(rows, new Dictionary<string, decimal>());

    [Theory]
    [InlineData(2027, "91.25")]
    [InlineData(2028, "91.50")]
    public void A_price_per_day_counts_each_day_of_the_year(int year, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            Of(Row(CalcKind.PerDay, 0.25m)).PerYear(year));

    [Fact]
    public void A_price_per_month_counts_twelve_times_and_a_price_per_year_once() =>
        Assert.Equal([120m, 75m], Of(Row(CalcKind.PerMonth, 10m), Row(CalcKind.PerYear, 75m)).Results(2027));

    [Fact]
    public void Usage_is_the_quantity_times_the_price_and_can_be_negative() =>
        Assert.Equal([1331.00m, -90.00m],
            Of(Row(CalcKind.Usage, 1.21m, 1100m), Row(CalcKind.Usage, -0.06m, 1500m)).Results(2027));

    [Fact]
    public void Fuel_and_tyres_share_the_kilometres_of_a_year()
    {
        var car = new Calculation(
            [
                Row(CalcKind.Distance, 2.00m, perUnit: 20m, shared: Kilometres),
                Row(CalcKind.Wear, 300m, perUnit: 60000m, shared: Kilometres),
            ],
            new Dictionary<string, decimal> { [Kilometres] = 5000m });

        Assert.Equal([500.00m, 25.00m], car.Results(2027));
        Assert.Equal(525.00m, car.PerYear(2027));
    }

    [Fact]
    public void A_percentage_counts_over_the_rows_above_it_in_its_own_block()
    {
        var water = Of(
            Row(CalcKind.PerYear, 500m, block: "Other"),
            Row(CalcKind.PerYear, 60m),
            Row(CalcKind.Usage, 1.50m, 100m),
            Row(CalcKind.Percent, 9m));

        Assert.Equal([500m, 60m, 150m, 18.90m], water.Results(2027));
        Assert.Equal(728.90m, water.PerYear(2027));
    }

    [Fact]
    public void Water_with_a_fixed_charge_usage_and_tax_is_228_90() =>
        Assert.Equal(228.90m,
            Of(Row(CalcKind.PerYear, 60m), Row(CalcKind.Usage, 1.50m, 100m), Row(CalcKind.Percent, 9m)).PerYear(2027));

    [Fact]
    public void The_example_of_the_design_is_2316_05_a_year()
    {
        decimal[] prices = [0.25m, 0.62m, 1.21m, 0.25m, 1.20m, 0.27m, -0.06m, 0.30m, -1.45m];
        decimal?[] quantities = [null, null, 1100m, null, null, 2400m, 1500m, null, null];
        var calculation = Of(Templates.PowerAndGas().Rows
            .Select((row, index) => row with { Price = prices[index], Quantity = quantities[index] })
            .ToArray());

        Assert.Equal(2316.05m, calculation.PerYear(2027));
        Assert.Equal(193.00m, calculation.For(Rhythm.Monthly, 2027));
    }

    [Fact]
    public void A_price_with_five_decimals_is_rounded_only_at_the_end()
    {
        var calculation = Of(Row(CalcKind.Usage, 0.12345m, 1000m), Row(CalcKind.Usage, 0.00444m, 1m));

        Assert.Equal([123.45m, 0.00444m], calculation.Results(2027));
        Assert.Equal(123.45m, calculation.PerYear(2027));
        Assert.Equal(0.01m, Of(Row(CalcKind.Usage, 0.00444m, 1m), Row(CalcKind.Usage, 0.00444m, 1m)).PerYear(2027));
    }

    [Theory]
    [InlineData(1, "100.00")]
    [InlineData(3, "300.00")]
    [InlineData(12, "1200.00")]
    public void One_payment_every_few_months_is_that_part_of_the_year(int months, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            Of(Row(CalcKind.PerMonth, 100m)).For(Rhythm.EveryMonths(months), 2027));

    [Fact]
    public void One_payment_every_few_weeks_matches_what_the_budget_counts_for_a_year()
    {
        var fourWeeks = Rhythm.EveryWeeks(4);

        var payment = Of(Row(CalcKind.PerYear, 1200m)).For(fourWeeks, 2027);

        Assert.Equal(91.99m, payment);
        Assert.Equal(1200m, BudgetLine.PerYear(LineKind.Bill, new AmountVersion(payment, fourWeeks, null)), 0);
    }

    [Theory]
    [InlineData(CalcKind.Distance, 5000, 0, "how far one unit of fuel goes")]
    [InlineData(CalcKind.Distance, 5000, null, "how far one unit of fuel goes")]
    [InlineData(CalcKind.Wear, 5000, 0, "how long it lasts")]
    [InlineData(CalcKind.Usage, null, null, "how much")]
    public void A_row_filled_in_half_says_what_is_missing_and_stops_the_calculation_from_being_used(
        CalcKind kind, int? quantity, int? perUnit, string missing)
    {
        var calculation = Of(Row(CalcKind.PerYear, 60m), Row(kind, 2m, quantity, perUnit), Row(CalcKind.Percent, 9m));

        Assert.Equal([null, missing, null], calculation.Missing);
        Assert.Equal([60m, null, 5.40m], calculation.Results(2027));
        Assert.Equal(65.40m, calculation.WithoutIncompleteRows().PerYear(2027));
        Assert.Throws<InvalidOperationException>(() => calculation.PerYear(2027));
        Assert.Throws<InvalidOperationException>(() => calculation.For(Rhythm.Monthly, 2027));
    }

    [Fact]
    public void A_row_without_a_typed_number_does_not_count_and_is_not_missing()
    {
        var calculation = Of(
            Row(CalcKind.PerYear, 60m),
            new CalcRow("Costs", "Panels", null, CalcKind.Usage, null, null, "kWh", null, null),
            new CalcRow("Costs", "Tyres", null, CalcKind.Wear, null, null, "km", null, Kilometres),
            Row(CalcKind.Percent, 10m),
            new CalcRow("Other", "Tax", null, CalcKind.Percent, 9m, null, null, null, null));

        Assert.All(calculation.Missing, Assert.Null);
        Assert.Equal([60m, null, null, 6m, null], calculation.Results(2027));
        Assert.Equal(66m, calculation.PerYear(2027));
    }

    [Fact]
    public void A_shared_number_that_is_not_typed_is_named_as_missing() =>
        Assert.Equal([Kilometres], Of(Row(CalcKind.Wear, 300m, 9m, 60000m, shared: Kilometres)).Missing);

    [Fact]
    public void A_calculation_is_a_detail_of_a_line()
    {
        ILineDetail detail = Of(Row(CalcKind.PerMonth, 10m));

        Assert.Equal(("calculation", 1, 120m), (detail.Type, detail.Version, detail.PerYear(2027)));
    }
}
