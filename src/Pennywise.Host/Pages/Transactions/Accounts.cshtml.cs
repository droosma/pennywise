using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class AccountsModel(TransactionStore store, Users users, Importer importer) : PageModel
{
    public string? Message { get; private set; }

    public bool Refused { get; private set; }

    public AccountForm Form { get; private set; } = new() { Owner = AccountForm.Joint };

    public IReadOnlyList<Account> Accounts { get; private set; } = [];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Read();
    }

    public IActionResult OnPost(AccountForm form)
    {
        Message = form.Problem(users);
        if (Message is null && store.Accounts().Any(account => account.Number == Account.Normalize(form.Number)))
            Message = "This account number is already known. Nothing is saved.";

        if (Message is not null)
        {
            Form = form;
            Refused = true;
            Read();
            return Page();
        }

        form.AddTo(store);
        importer.PlaceUnplaced();
        return RedirectToPage();
    }

    private void Read()
    {
        Accounts = store.Accounts();
        Owners = AccountForm.Owners(users);
    }
}
