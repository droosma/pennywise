using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class OwnAccountRow
{
    public string Number { get; set; } = "";

    public bool Own { get; set; }

    public string? Name { get; set; }

    public string? Kind { get; set; }

    public string? Owner { get; set; }
}

public sealed record OwnAccountLine(
    OwnAccountGuess Guess, OwnAccountRow Form, IReadOnlyList<Payment> Payments, string? Problem);

[ExpiredForm]
public sealed class OwnAccountsModel(
    OwnAccountGuesses guesses, TransactionStore store, BalanceStore balances, Users users, Importer importer,
    SavedNotices notices, BankNames names) : PageModel
{
    public static IReadOnlyList<(AccountKind Value, string Label)> Kinds { get; } =
    [
        (AccountKind.Pot, "Savings (pot)"),
        (AccountKind.Bills, "Savings for bills"),
        (AccountKind.Joint, "Joint account"),
        (AccountKind.Personal, "Personal account"),
        (AccountKind.CreditCard, "Credit card"),
    ];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public IReadOnlyList<OwnAccountLine> Lines { get; private set; } = [];

    public Naming Naming { get; private set; } = Naming.None;

    public string? Message { get; private set; }

    public Notice? Notice { get; private set; }

    public string? Number { get; private set; }

    public void OnGet(string? number, string? melding, string? fout)
    {
        Notice = notices.Find(melding);
        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        Show(number, []);
    }

    public IActionResult OnPost(string? number, List<OwnAccountRow> rows)
    {
        Show(number, rows);
        var offered = Lines.Select(line => line.Guess.Number).ToHashSet();
        if (rows.Count == 0 || rows.Any(row => !offered.Contains(row.Number)))
        {
            Message = "This list changed in the meantime, so nothing is saved. Check it and save again.";
            return Page();
        }

        Lines = Lines.Select(line => line with { Problem = line.Form.Own ? Problem(line.Form) : null }).ToList();
        var second = Lines
            .Where(line => line.Form.Own && line.Problem is null && line.Form.Kind == nameof(AccountKind.Bills))
            .Skip(1)
            .Select(line => line.Guess.Number)
            .ToHashSet();
        Lines = Lines
            .Select(line => second.Contains(line.Guess.Number)
                ? line with { Problem = "Only one account can have the kind Savings for bills." }
                : line)
            .ToList();
        if (Lines.Any(line => line.Problem is not null))
        {
            Message = "Nothing is saved. Correct the rows with a message.";
            return Page();
        }

        var own = rows.Where(row => row.Own)
            .Select(row => (row.Number, row.Name!.Trim(), Enum.Parse<AccountKind>(row.Kind!), row.Owner!))
            .ToList();
        var notOwn = rows.Where(row => !row.Own).Select(row => row.Number).ToList();
        var before = AccountForm.Bills(store, balances);
        var added = store.ConfirmOwnAccounts(own, notOwn, CurrentUser.From(User)!.Id).ToHashSet();
        var transfers = importer.PlaceUnplaced().Values
            .Count(placement => placement is Placement.Transfer transfer && added.Contains(transfer.OtherAccountId));

        var text = new List<string>
        {
            $"Saved: {Count(added.Count, "own account")}. {Count(transfers, "payment")} placed as transfer.",
        };
        var link = new NoticeLink("See what is to do", "/transacties?toon=te-doen");
        NoticeRows? left = null;
        if (notOwn.Count > 0)
        {
            var unticked = Lines.Where(line => !line.Form.Own).Select(line => new NoticeRow(
                string.IsNullOrWhiteSpace(line.Form.Name) ? line.Guess.Name : line.Form.Name.Trim(),
                AccountForm.Money(line.Guess).Split(", "),
                Count(line.Guess.Payments, "payment"))).ToList();
            left = new NoticeRows(unticked, $"Not ticked: {Count(unticked.Count, "account")}");
            link = new NoticeLink("Find them under Own accounts", "/transacties/rekeningen");
        }

        if (AccountForm.BillsChange(before, AccountForm.Bills(store, balances)) is { } change)
            text.Add(change);

        return RedirectToPage(new { melding = notices.Add(new Notice(text, link) { Rows = left }) });
    }

    public static string Count(int number, string word) => number == 1 ? $"1 {word}" : $"{number} {word}s";

    public static string Day(DateOnly date) => date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    private string? Problem(OwnAccountRow row) =>
        string.IsNullOrWhiteSpace(row.Name) ? "Enter a name for this account."
        : Kinds.All(kind => kind.Value.ToString() != row.Kind) ? "Choose the kind of this account."
        : Owners.All(owner => owner.Value != row.Owner) ? "Choose who owns this account."
        : null;

    private void Show(string? number, IReadOnlyList<OwnAccountRow> posted)
    {
        var state = guesses.Read();
        Naming = names.Read();
        Owners = AccountForm.Owners(users)
            .Select(owner => owner.Value == AccountForm.Joint ? (owner.Value, "Joint") : owner)
            .ToList();
        var offered = state.Guesses.ToList();
        if (number is not null && state.Describe(number) is { } asked)
        {
            Number = asked.Number;
            if (offered.All(guess => guess.Number != asked.Number))
                offered.Insert(0, asked);
        }

        Lines = offered
            .Select(guess => new OwnAccountLine(
                guess,
                posted.FirstOrDefault(row => row.Number == guess.Number) ?? new OwnAccountRow
                {
                    Number = guess.Number,
                    Own = true,
                    Name = guess.Name,
                    Kind = guess.Kind.ToString(),
                    Owner = AccountForm.Joint,
                },
                state.Payments
                    .Where(payment => Account.Normalize(payment.Transaction.CounterAccount) == guess.Number)
                    .OrderByDescending(payment => payment.Transaction.Date)
                    .ToList(),
                null))
            .ToList();
    }
}
