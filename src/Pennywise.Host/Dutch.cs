using System.Globalization;
using Pennywise.Core;

namespace Pennywise.Host;

public static class Dutch
{
    private static readonly NumberFormatInfo Numbers = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    private static readonly string[] Months =
    [
        "januari", "februari", "maart", "april", "mei", "juni",
        "juli", "augustus", "september", "oktober", "november", "december",
    ];

    public static string Euro(decimal amount)
    {
        var rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var sign = rounded < 0 ? "-" : "";
        return $"{sign}€ {Math.Abs(rounded).ToString("N2", Numbers)}";
    }

    public static string Rhythm(Rhythm rhythm) => (rhythm.Months, rhythm.Weeks) switch
    {
        (1, _) => "per maand",
        (12, _) => "per jaar",
        (0, 1) => "per week",
        (0, var weeks) => $"elke {weeks} weken",
        (var months, _) => $"elke {months} maanden",
    };

    public static string Percent(decimal fraction) =>
        $"{Math.Round(fraction * 100, 1, MidpointRounding.AwayFromZero).ToString("0.#", Numbers)}%";

    public static string Date(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Day} {Months[date.Month - 1]} {date.Year}");
}
