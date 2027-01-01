using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class CardForm
{
    public const string New = "new";

    public string Key { get; set; } = "";

    public string Account { get; set; } = "";

    public string Name { get; set; } = "";

    public string Owner { get; set; } = "";

    public string? Number { get; set; }

    public IReadOnlyList<string> CardNumbers => (Key ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    public string NewNumber() =>
        Core.Account.Normalize(Number ?? "") is { Length: > 0 } typed ? typed
        : CardNumbers.FirstOrDefault()?.Replace('*', 'X') ?? "";

    public string? Problem(Users users, IReadOnlyList<Account> accounts)
    {
        if (Account != New)
        {
            return accounts.Any(account => $"{account.Id}" == Account && account.Kind == AccountKind.CreditCard)
                ? null
                : "Choose which card this is. Nothing of this file is saved yet.";
        }

        var number = NewNumber();
        if (number.Length == 0)
            return "Enter the number of the card account. This file has no card number.";
        if (accounts.Any(account => account.Number == number))
            return "This account number is already known. Choose that account, or leave the number out.";

        var problem = new AccountForm { Number = number, Name = Name, Kind = nameof(AccountKind.CreditCard), Owner = Owner }
            .Problem(users);
        return problem
            ?? (accounts.Any(account => string.Equals(account.Name, Name.Trim(), StringComparison.OrdinalIgnoreCase))
                ? $"There is already an account with the name {Name.Trim()}. Give another name."
                : null);
    }
}
