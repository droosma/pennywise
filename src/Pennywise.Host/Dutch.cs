using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;
using Pennywise.Core;

namespace Pennywise.Host;

public static partial class Dutch
{
    private static readonly NumberFormatInfo Numbers = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    private static readonly string[] Months =
    [
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December",
    ];

    public static string Euro(decimal amount)
    {
        var rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var sign = rounded < 0 ? "-" : "";
        return $"{sign}€ {Math.Abs(rounded).ToString("N2", Numbers)}";
    }

    public static HtmlString Amount(decimal amount)
    {
        var text = Euro(amount);
        var cents = text.LastIndexOf(',');
        return new HtmlString($"{text[..cents]}<small>{text[cents..]}</small>");
    }

    public static bool TryAmount(string text, out decimal amount)
    {
        amount = 0m;
        var match = TypedAmount().Match(text.Replace("€", "").Trim());
        if (!match.Success)
            return false;

        var whole = match.Groups["whole"].Value.Replace(".", "");
        var cents = match.Groups["cents"].Value;
        amount = decimal.Parse(cents.Length == 0 ? whole : $"{whole}.{cents}", CultureInfo.InvariantCulture);
        if (match.Groups["sign"].Success)
            amount = -amount;

        return true;
    }

    public static string Change(decimal amount)
    {
        var text = Euro(amount);
        return amount > 0 && text != Euro(0m) ? $"+{text}" : text;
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

    public static string PercentChange(decimal fraction)
    {
        var text = Percent(fraction);
        return fraction > 0 && text != Percent(0m) ? $"+{text}" : text;
    }

    public static string Month(int month) => Months[month - 1];

    public static string Date(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Day} {Months[date.Month - 1]} {date.Year}");

    [GeneratedRegex(@"^(?<sign>-)?\s*(?:(?<whole>[1-9][0-9]{0,2}(?:\.[0-9]{3}){1,2}|[0-9]{1,9})(?:,(?<cents>[0-9]{1,2}))?|(?<whole>[0-9]{1,9})\.(?<cents>[0-9]{1,2}))\z")]
    private static partial Regex TypedAmount();
}
