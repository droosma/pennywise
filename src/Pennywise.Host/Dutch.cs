using System.Globalization;
using System.Text.Encodings.Web;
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

    public static string Euro(decimal amount) => Money.Euro(amount);

    public static string There(decimal amount) =>
        Money.Euro(amount) is var text && text.StartsWith('-') ? $"− {text[1..]}" : text;

    public static HtmlString Amount(decimal amount)
    {
        var text = Euro(amount);
        var cents = text.LastIndexOf(',');
        return new HtmlString($"{text[..cents]}<small>{text[cents..]}</small>");
    }

    public static HtmlString Balance(decimal amount) =>
        Math.Round(amount, 2, MidpointRounding.AwayFromZero) < 0 ? Signed(amount) : Amount(amount);

    public static string BalanceText(decimal amount) =>
        Math.Round(amount, 2, MidpointRounding.AwayFromZero) < 0 ? $"− {Euro(-amount)}" : Euro(amount);

    public static string Day(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Day} {Months[date.Month - 1]}");

    public static HtmlString Signed(decimal amount)
    {
        var cents = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var sign = cents > 0 ? "+ " : cents < 0 ? "− " : "";
        return new HtmlString($"{sign}{Amount(Math.Abs(cents)).Value}");
    }

    public static string Names(IReadOnlyList<string> names) => names.Count < 2
        ? string.Concat(names)
        : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    public static IHtmlContent SmallCents(string text) =>
        new HtmlString(Cents().Replace(HtmlEncoder.Default.Encode(text).Replace("&#x20AC;", "€"), "$1<small>$2</small>"));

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

    public static bool TryNumber(string text, out decimal number)
    {
        number = 0m;
        var match = TypedNumber().Match(text.Replace("€", "").Trim());
        if (!match.Success)
            return false;

        var whole = match.Groups["whole"].Value.Replace(".", "");
        var decimals = match.Groups["decimals"].Value;
        number = decimal.Parse(decimals.Length == 0 ? whole : $"{whole}.{decimals}", CultureInfo.InvariantCulture);
        if (match.Groups["sign"].Success)
            number = -number;

        return true;
    }

    public static string Number(decimal number) =>
        number.ToString($"N{number.Scale}", Numbers);

    public static string Change(decimal amount)
    {
        var text = Euro(amount);
        return amount > 0 && text != Euro(0m) ? $"+{text}" : text;
    }

    public static string MoreOrLess(decimal difference)
    {
        var text = Euro(Math.Abs(difference));
        return text == Euro(0m) ? "No difference" : $"{text} {(difference > 0 ? "more" : "less")}";
    }

    public static string Grouped(decimal amount) => amount.ToString("N0", Numbers);

    public static decimal? OtherReading(string typed)
    {
        var match = PointAndThreeDigits().Match(typed.Replace("€", "").Trim());
        return match.Success
            ? Math.Round(decimal.Parse(match.Value, CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero)
            : null;
    }

    public static string Rhythm(Rhythm rhythm) => (rhythm.Months, rhythm.Weeks) switch
    {
        (1, _) => "per month",
        (12, _) => "per year",
        (0, 1) => "per week",
        (0, var weeks) => $"every {weeks} weeks",
        (var months, _) => $"every {months} months",
    };

    public static string Percent(decimal fraction) =>
        $"{Math.Round(fraction * 100, 1, MidpointRounding.AwayFromZero).ToString("0.#", Numbers)}%";

    public static string PercentChange(decimal fraction)
    {
        var text = Percent(fraction);
        return fraction > 0 && text != Percent(0m) ? $"+{text}" : text;
    }

    public static string Month(int month) => Months[month - 1];

    public static string Period(DateOnly month, HouseholdMonths months)
    {
        var start = months.StartOf(month);
        return start == month && months.EndOf(month) == month.AddMonths(1).AddDays(-1)
            ? MonthYear(month)
            : $"{MonthYear(month)}, from {Day(start)}";
    }

    public static string MonthYear(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{Months[date.Month - 1]} {date.Year}");

    public static string Date(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Day} {Months[date.Month - 1]} {date.Year}");

    [GeneratedRegex(@"^[1-9][0-9]{0,2}\.[0-9]{3}\z")]
    private static partial Regex PointAndThreeDigits();

    [GeneratedRegex("(€ [0-9.]+)(,[0-9]{2})")]
    private static partial Regex Cents();

    [GeneratedRegex(@"^(?<sign>-)?\s*(?:(?<whole>[1-9][0-9]{0,2}(?:\.[0-9]{3}){1,2}|[0-9]{1,9})(?:,(?<cents>[0-9]{1,2}))?|(?<whole>[0-9]{1,9})\.(?<cents>[0-9]{1,2}))\z")]
    private static partial Regex TypedAmount();

    [GeneratedRegex(@"^(?<sign>-)?\s*(?:(?<whole>[1-9][0-9]{0,2}(?:\.[0-9]{3}){1,2}|[0-9]{1,9})(?:,(?<decimals>[0-9]{1,5}))?|(?<whole>[0-9]{1,9})\.(?<decimals>[0-9]{1,5}))\z")]
    private static partial Regex TypedNumber();
}
