using System.Globalization;

namespace Pennywise.Host.Tests;

public sealed class DutchTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    public void Amounts_and_dates_are_Dutch_whatever_the_language_of_the_machine(string language)
    {
        CultureInfo.CurrentCulture = new CultureInfo(language);

        Assert.Equal("€ 1.234,50", Dutch.Euro(1234.5m));
        Assert.Equal("-€ 12,00", Dutch.Euro(-12m));
        Assert.Equal("24 februari 2026", Dutch.Date(new DateOnly(2026, 2, 24)));
    }

    [Theory]
    [InlineData("0", "€ 0,00")]
    [InlineData("0.005", "€ 0,01")]
    [InlineData("-0.004", "€ 0,00")]
    [InlineData("1234567.891", "€ 1.234.567,89")]
    public void An_amount_is_rounded_to_cents_when_shown(string amount, string shown) =>
        Assert.Equal(shown, Dutch.Euro(decimal.Parse(amount, CultureInfo.InvariantCulture)));
}
