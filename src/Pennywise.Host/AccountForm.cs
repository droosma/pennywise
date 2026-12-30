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
        (nameof(AccountKind.Joint), "Joint account"),
        (nameof(AccountKind.Bills), "Bills account"),
        (nameof(AccountKind.Pot), "Savings account"),
        (nameof(AccountKind.Personal), "Personal account"),
    ];

    public static IReadOnlyList<(string Value, string Label)> Owners(Users users) =>
    [
        (Joint, "Joint"),
        .. users.Persons().Select(person => (person, person)),
    ];

    public static string Label(IReadOnlyList<(string Value, string Label)> options, string value) =>
        options.FirstOrDefault(option => option.Value == value).Label ?? value;

    public string? Problem(Users users)
    {
        var number = Account.Normalize(Number ?? "");
        if (number.Length == 0 || !number.All(char.IsAsciiLetterOrDigit))
            return "Enter an account number with only letters and digits.";
        if (string.IsNullOrWhiteSpace(Name))
            return $"Give account {number} a name.";
        if (Kinds.All(kind => kind.Value != Kind))
            return $"Choose the kind of account {number}.";

        return Owners(users).All(owner => owner.Value != Owner) ? $"Choose whose account {number} is." : null;
    }

    public void AddTo(TransactionStore store) =>
        store.AddAccount(Account.Normalize(Number), Name.Trim(), Enum.Parse<AccountKind>(Kind), Owner);
}
