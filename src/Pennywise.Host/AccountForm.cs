using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AccountForm
{
    public const string Joint = "joint";

    public string Number { get; set; } = "";

    public string Name { get; set; } = "";

    public string Kind { get; set; } = "";

    public string Owner { get; set; } = "";

    public static IReadOnlyList<(string Value, string Label)> Kinds { get; } =
    [
        (nameof(AccountKind.Joint), "Gezamenlijke rekening"),
        (nameof(AccountKind.Bills), "Lastenrekening"),
        (nameof(AccountKind.Pot), "Spaarrekening"),
        (nameof(AccountKind.Personal), "Persoonlijke rekening"),
    ];

    public static IReadOnlyList<(string Value, string Label)> Owners(Users users) =>
    [
        (Joint, "Gezamenlijk"),
        .. users.All().Select(user => (user.Id, user.Name.Length > 0 ? user.Name : user.Id)),
    ];

    public static string Label(IReadOnlyList<(string Value, string Label)> options, string value) =>
        options.FirstOrDefault(option => option.Value == value).Label ?? value;

    public string? Problem(Users users)
    {
        var number = Account.Normalize(Number ?? "");
        if (number.Length == 0 || !number.All(char.IsAsciiLetterOrDigit))
            return "Vul een rekeningnummer in met alleen letters en cijfers.";
        if (string.IsNullOrWhiteSpace(Name))
            return $"Geef rekening {number} een naam.";
        if (Kinds.All(kind => kind.Value != Kind))
            return $"Kies het soort van rekening {number}.";

        return Owners(users).All(owner => owner.Value != Owner) ? $"Kies van wie rekening {number} is." : null;
    }

    public void AddTo(TransactionStore store) =>
        store.AddAccount(Account.Normalize(Number), Name.Trim(), Enum.Parse<AccountKind>(Kind), Owner);
}
