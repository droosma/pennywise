using System.Globalization;

namespace Pennywise.Host.Tests;

public sealed class DutchTests : IDisposable
{
    [Theory]
    [InlineData("-0,06", "-0,06")]
    [InlineData("1,23456", "1,23456")]
    [InlineData("1.100", "1.100")]
    [InlineData("€ 5", "5")]
    [InlineData("0.12345", "0,12345")]
    public void A_price_or_quantity_is_read_with_five_decimals_and_shown_as_typed(string typed, string shown)
    {
        Assert.True(Dutch.TryNumber(typed, out var number));
        Assert.Equal(shown, Dutch.Number(number));
    }

    [Theory]
    [InlineData("1,123456")]
    [InlineData("abc")]
    [InlineData("1,2,3")]
    public void Six_decimals_or_words_are_no_number(string typed) => Assert.False(Dutch.TryNumber(typed, out _));

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("nl-NL")]
    public void Amounts_are_Dutch_and_dates_English_whatever_the_language_of_the_machine(string language)
    {
        CultureInfo.CurrentCulture = new CultureInfo(language);

        Assert.Equal("€ 1.234,50", Dutch.Euro(1234.5m));
        Assert.Equal("-€ 12,00", Dutch.Euro(-12m));
        Assert.Equal("24 February 2026", Dutch.Date(new DateOnly(2026, 2, 24)));
    }

    [Theory]
    [InlineData("0", "€ 0,00")]
    [InlineData("0.005", "€ 0,01")]
    [InlineData("-0.004", "€ 0,00")]
    [InlineData("1234567.891", "€ 1.234.567,89")]
    public void An_amount_is_rounded_to_cents_when_shown(string amount, string shown) =>
        Assert.Equal(shown, Dutch.Euro(decimal.Parse(amount, CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("1234.5", "€ 1.234<small>,50</small>")]
    [InlineData("-12", "-€ 12<small>,00</small>")]
    public void An_amount_for_a_page_has_small_cents(string amount, string shown) =>
        Assert.Equal(shown, Dutch.Amount(decimal.Parse(amount, CultureInfo.InvariantCulture)).Value);

    [Theory]
    [InlineData("1.234,50", "1234.50")]
    [InlineData("1234,50", "1234.50")]
    [InlineData("1234.50", "1234.50")]
    [InlineData("1.234", "1234")]
    [InlineData("1.234.567", "1234567")]
    [InlineData("12,5", "12.5")]
    [InlineData(" € 12 ", "12")]
    [InlineData("-5", "-5")]
    public void A_typed_amount_is_read(string typed, string amount)
    {
        Assert.True(Dutch.TryAmount(typed, out var read));
        Assert.Equal(decimal.Parse(amount, CultureInfo.InvariantCulture), read);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("12,345")]
    [InlineData("1,234.50")]
    [InlineData("0.500")]
    [InlineData("12.34,5")]
    [InlineData("1234567890")]
    public void Text_that_is_no_amount_is_not_read(string typed) => Assert.False(Dutch.TryAmount(typed, out _));
}
