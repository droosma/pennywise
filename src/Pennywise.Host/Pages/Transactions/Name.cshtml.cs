using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class NameModel(TransactionStore store, BankNames names, SavedNotices notices) : PageModel
{
    public IActionResult OnGet(string? fout) => fout == "verlopen"
        ? Redirect($"/transacties?melding={notices.Add(Notice.Expired)}")
        : Redirect("/transacties");

    public IActionResult OnPost(long id, string? name, string? back)
    {
        var target = Url.IsLocalUrl(back) && back.StartsWith("/transacties", StringComparison.Ordinal)
            ? back
            : "/transacties";
        var separator = target.Contains('?') ? '&' : '?';
        return Redirect($"{target}{separator}melding={notices.Add(new Notice([Save(id, name)]))}#saved");
    }

    private string Save(long id, string? name)
    {
        if (store.Payments().SingleOrDefault(payment => payment.Id == id)?.Transaction is not { } payment
            || PartyNames.Key(payment) is not { } key)
        {
            return "Nothing is saved: this payment cannot get a name.";
        }

        var given = BankWords.Cut(name?.Trim() ?? "", BankWords.LongestTitle);
        var had = names.Read().Parties.Own(payment) is not null;
        store.NameParty(key, given);
        if (given.Length > 0)
            return $"Saved: this company is now called {given}.";

        var done = had ? "Saved: your name is taken away." : "Nothing changed: there was no name here to take away.";
        return names.Read().Parties.Of(payment) is { } other
            ? $"{done} It is still called {other.Name}, after another payment of this company."
            : done;
    }
}
