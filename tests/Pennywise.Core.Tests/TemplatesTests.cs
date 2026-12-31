using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class TemplatesTests
{
    [Fact]
    public void Every_template_file_is_read_and_complete()
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "templates"), "*.json");
        var templates = Templates.All();

        Assert.Equal(files.Length, templates.Count);
        Assert.Equal(templates.Count, templates.Select(template => template.Name).Distinct().Count());
        Assert.All(templates, template =>
        {
            Assert.NotEmpty(template.Name);
            Assert.All(template.Rows, row =>
            {
                Assert.NotEmpty(row.Block);
                Assert.NotEmpty(row.Name);
                Assert.True(Enum.IsDefined(row.Kind));
                var counted = row.Kind is CalcKind.Usage or CalcKind.Distance or CalcKind.Wear;
                Assert.Equal(counted, !string.IsNullOrEmpty(row.Unit));
                Assert.True(counted || row.SharedName is null);
                Assert.Equal((null, null, null), (row.Price, row.Quantity, row.PerUnit));
            });
        });
    }

    [Fact]
    public void The_named_templates_have_their_rows()
    {
        Assert.Equal(["Gas", "Power"], Templates.PowerAndGas().Rows.Select(row => row.Block).Distinct());
        Assert.Equal([CalcKind.PerYear, CalcKind.Usage, CalcKind.Percent], Templates.Water().Rows.Select(row => row.Kind));
        Assert.Equal(["Kilometres a year"], Templates.Car().Rows.Select(row => row.SharedName).OfType<string>().Distinct());
        Assert.Empty(Templates.Empty().Rows);
    }

    [Fact]
    public void The_choices_are_in_the_order_of_their_files() =>
        Assert.Equal(["Power and gas", "Water", "Car per kilometre", "Own rows"], Templates.All().Select(template => template.Name));

    [Theory]
    [InlineData(false, null, null)]
    [InlineData(true, 300, 60000)]
    public void A_kept_template_holds_prices_only_when_asked(bool withPrices, int? price, int? perUnit)
    {
        var row = new CalcRow("Driving", "Tyres", "winter", CalcKind.Wear, 300m, 5000m, "km", 60000m, null);

        var kept = CalcTemplate.Keep("My car", new Calculation([row], new Dictionary<string, decimal>()), withPrices);

        Assert.Equal("My car", kept.Name);
        Assert.Equal(row with { Quantity = null, Price = price, PerUnit = perUnit }, Assert.Single(kept.Rows));
    }
}
