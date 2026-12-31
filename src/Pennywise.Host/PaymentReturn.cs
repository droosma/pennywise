namespace Pennywise.Host;

public static class PaymentReturn
{
    public static bool Allowed(string url) =>
        url.StartsWith("/transacties", StringComparison.Ordinal) || url.StartsWith("/budget/regel/", StringComparison.Ordinal);

    public static bool IsList(string url) =>
        url == "/transacties" || url.StartsWith("/transacties?", StringComparison.Ordinal)
        || url.StartsWith("/budget/regel/", StringComparison.Ordinal);

    public static string To(string back, string notice, long paymentId, string otherwise = "")
    {
        var url = $"{back}{(back.Contains('?') ? '&' : '?')}melding={notice}";
        return IsList(back) ? $"{url}&rij={paymentId}" : $"{url}{otherwise}";
    }
}
