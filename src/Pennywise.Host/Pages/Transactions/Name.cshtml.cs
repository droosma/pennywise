using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class NameModel(TransactionStore store, SavedNotices notices) : PageModel
{
    public IActionResult OnGet() => Redirect("/transacties");

    public IActionResult OnPost(long id, string? name, string? back)
    {
        var target = Url.IsLocalUrl(back) && back.StartsWith("/transacties", StringComparison.Ordinal)
            ? back
            : "/transacties";
        var payments = store.Payments();
        var payment = payments.SingleOrDefault(payment => payment.Id == id);
        var given = BankWords.Cut(name?.Trim() ?? "", BankWords.LongestTitle);
        string text;
        if (payment is null || BankWords.PartyKey(payment.Transaction) is null)
        {
            text = "Nothing is saved: this payment cannot get a name.";
        }
        else
        {
            var known = payments.Select(other => other.Transaction).ToList();
            foreach (var key in BankWords.KeysToName(payment.Transaction, given, store.PartyNames(), known))
                store.NameParty(key, given);
            var where = BankWords.SeveralCompaniesShare(payment.Transaction, known) ? "" : ", on every payment";
            text = given.Length > 0
                ? $"Saved: this company is now called {given}{where}."
                : "Saved: the name is taken away. The text of the bank is used again.";
        }

        var separator = target.Contains('?') ? '&' : '?';
        return Redirect($"{target}{separator}melding={notices.Add(new Notice([text]))}#saved");
    }
}
