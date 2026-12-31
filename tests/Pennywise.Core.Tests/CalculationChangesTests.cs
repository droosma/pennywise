using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class CalculationChangesTests
{
    [Fact]
    public void What_changed_is_a_price_the_usage_or_a_row()
    {
        var older = Of(5000m,
            Row("Fuel", CalcKind.Distance, 1.90m, perUnit: 18m),
            Row("Water", CalcKind.Usage, 1.50m, quantity: 100m),
            Row("Old", CalcKind.PerYear, 1m));
        var newer = Of(6000m,
            Row("Fuel", CalcKind.Distance, 1.95m, perUnit: 18m),
            Row("Water", CalcKind.Usage, 1.50m, quantity: 120m),
            Row("New", CalcKind.PerYear, 1m));

        Assert.Equal(
        [
            new CalcChange("", "Kilometres a year", CalcChangeKind.Usage, 5000m, 6000m, null),
            new CalcChange("Costs", "Fuel", CalcChangeKind.Price, 1.90m, 1.95m, "u"),
            new CalcChange("Costs", "Water", CalcChangeKind.Usage, 100m, 120m, "u"),
            new CalcChange("Costs", "New", CalcChangeKind.Added, null, null, null),
            new CalcChange("Costs", "Old", CalcChangeKind.Removed, null, null, null),
        ], CalculationChanges.Between(older, newer));
    }

    [Fact]
    public void A_usage_without_a_price_has_no_result_and_says_so()
    {
        var calculation = Of(0m, Row("Charge", CalcKind.Usage, null, 100m));

        Assert.Equal(["the price"], calculation.Missing);
        Assert.Equal([null], calculation.Results(2027));
    }

    private static CalcRow Row(string name, CalcKind kind, decimal? price, decimal? quantity = null, decimal? perUnit = null) =>
        new("Costs", name, null, kind, price, quantity, "u", perUnit, null);

    private static Calculation Of(decimal kilometres, params CalcRow[] rows) =>
        new(rows, new Dictionary<string, decimal> { ["Kilometres a year"] = kilometres });
}
