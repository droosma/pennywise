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

    public string Bank { get; set; } = "";

    public DateOnly First { get; set; }

    public DateOnly Last { get; set; }

    public int Payments { get; set; }

    public static IReadOnlyList<(string Value, string Label)> Kinds { get; } =
    [
        (nameof(AccountKind.Joint), "Joint account"),
        (nameof(AccountKind.Bills), "Savings for bills"),
        (nameof(AccountKind.Pot), "Savings account"),
        (nameof(AccountKind.Personal), "Personal account"),
        (nameof(AccountKind.CreditCard), "Credit card"),
    ];

    public static IReadOnlyList<(string Value, string Label)> Owners(Users users) =>
    [
        (Joint, "Joint"),
        .. users.Persons().Select(person => (person, person)),
    ];

    public static string Label(IReadOnlyList<(string Value, string Label)> options, string value) =>
        options.FirstOrDefault(option => option.Value == value).Label ?? value;

    public static Account? Bills(TransactionStore store, BalanceStore balances)
    {
        var id = balances.BillsAccount;
        return store.Accounts().FirstOrDefault(account => account.Id == id);
    }

    public static string? BillsChange(Account? before, Account? after) =>
        before is null || before.Id == after?.Id ? null
        : after is null ? "Pennywise does not know now where the money for bills waits. Choose an account under Own accounts."
        : $"{after.Name} is now used for this, not {before.Name}.";

    public static string Money(OwnAccountGuess guess) => guess is { In: > 0, Out: > 0 }
        ? $"{Dutch.Euro(guess.In)} in, {Dutch.Euro(guess.Out)} out"
        : Dutch.Euro(guess.In + guess.Out);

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
