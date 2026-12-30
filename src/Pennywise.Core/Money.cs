using System.Globalization;

namespace Pennywise.Core;

public static class Money
{
    private static readonly NumberFormatInfo Numbers = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    public static string Euro(decimal amount)
    {
        var rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var sign = rounded < 0 ? "-" : "";
        return $"{sign}€ {Math.Abs(rounded).ToString("N2", Numbers)}";
    }
}
