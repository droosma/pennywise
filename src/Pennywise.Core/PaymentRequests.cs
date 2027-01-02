using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record PaymentRequest(string Person, string Reason);

public static partial class PaymentRequests
{
    private const string Iban = @"[A-Z]{2}\d{2}[A-Z]{4}\d{10}";

    internal const string Surname =
        @"(?:(?i:van|de|den|der|ter|ten|het|'t|op|in)\s+)*\p{Lu}[\p{L}'’]+" +
        @"(?:(?:\s*-\s*|\s+)(?:(?i:van|de|den|der|ter|ten)\s+)*\p{Lu}[\p{L}'’]+)*";

    private const string Person =
        @"(?:(?i:hr|dhr|mw|mevr)\.?\s+)?(?:\p{Lu}\.\s?|\p{Lu}\s)+" + Surname;

    private static readonly (Regex Form, bool Coded)[] Forms =
    [
        (NameNumberReason(), true),
        (ReasonFromName(), false),
    ];

    public static PaymentRequest? Of(BankTransaction payment)
    {
        if (!BankWords.IsBank(payment.CounterName))
            return null;

        foreach (var (form, coded) in Forms)
        {
            var text = coded ? BankWords.Spaced(payment.Description) : BankWords.WithoutNoise(payment);
            if (form.Match(text) is { Success: true } found)
                return new PaymentRequest(found.Groups["name"].Value.Trim(), BankWords.Tidied(found.Groups["reason"].Value));
        }

        return null;
    }

    [GeneratedRegex(@"^(?<name>[^\d]+?)\s*" + Iban + @"\s*\d+\s*(?<reason>.*?)\s*" + Iban + "$")]
    private static partial Regex NameNumberReason();

    [GeneratedRegex(@"^(?<reason>.*?)(?<![\p{L}\p{Nd}])(?i:van)\s+(?<name>" + Person +
        @"(?:\s+(?i:eo|e/o|en/of|en|&|cj)\s+" + Person + @")?)$")]
    private static partial Regex ReasonFromName();
}
