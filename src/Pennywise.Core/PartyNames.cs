namespace Pennywise.Core;

public sealed record GivenName(string Name, bool FromOtherKey);

public sealed class PartyNames
{
    private readonly IReadOnlyDictionary<string, string> _names;
    private readonly Dictionary<string, string> _onlyCreditor;

    public PartyNames(IReadOnlyDictionary<string, string> names, IEnumerable<BankTransaction> payments)
    {
        _names = names;
        _onlyCreditor = payments
            .Where(payment => Creditor(payment) is not null && Number(payment) is not null)
            .GroupBy(payment => Number(payment)!, payment => Creditor(payment)!)
            .Select(account => (Number: account.Key, Creditors: account.Distinct().ToList()))
            .Where(account => account.Creditors.Count == 1)
            .ToDictionary(account => account.Number, account => account.Creditors[0]);
    }

    public static PartyNames None { get; } = new(new Dictionary<string, string>(), []);

    public static string? Key(BankTransaction payment) => Creditor(payment) ?? Number(payment);

    public string? Own(BankTransaction payment) => Named(Key(payment));

    public GivenName? Of(BankTransaction payment)
    {
        if (Own(payment) is { } own)
            return new GivenName(own, false);

        var number = Number(payment);
        var other = Creditor(payment) is not null ? number
            : number is not null ? _onlyCreditor.GetValueOrDefault(number)
            : null;
        return Named(other) is { } name ? new GivenName(name, true) : null;
    }

    private string? Named(string? key) => key is null ? null : _names.GetValueOrDefault(key);

    private static string? Creditor(BankTransaction payment) =>
        string.IsNullOrWhiteSpace(payment.CreditorId) ? null : payment.CreditorId.Trim().ToUpperInvariant();

    private static string? Number(BankTransaction payment) =>
        Account.Normalize(payment.CounterAccount) is { Length: > 0 } number ? number : null;
}
