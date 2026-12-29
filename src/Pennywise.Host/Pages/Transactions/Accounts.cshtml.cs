using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class AccountsModel(TransactionStore store, Users users, Importer importer) : PageModel
{
    public string? Message { get; private set; }

    public AccountForm Form { get; private set; } = new() { Owner = AccountForm.Joint };

    public IReadOnlyList<Account> Accounts { get; private set; } = [];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "De pagina was verlopen. Er is niets opgeslagen. Probeer het opnieuw.";
        Read();
    }

    public IActionResult OnPost(AccountForm form)
    {
        Message = form.Problem(users);
        if (Message is null && store.Accounts().Any(account => account.Number == Account.Normalize(form.Number)))
            Message = "Dit rekeningnummer is al bekend. Er is niets opgeslagen.";

        if (Message is not null)
        {
            Form = form;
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
