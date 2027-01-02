using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record PutBackWhat(Account To, decimal Open, decimal Amount, string? From, string Words);

[ExpiredForm]
public sealed class BorrowedModel(LoanReader reader, LoanStore loans, LoanUndos undos, SavedNotices notices) : PageModel
{
    public const string Path = "/transacties/geleend";

    public const int NameLength = 60;

    private const string Changed = "This changed in the meantime, so nothing is saved. Look at the list again.";

    public LoanView View { get; private set; } = null!;

    public Notice? Notice { get; private set; }

    public PutBackWhat? Put { get; private set; }

    public IEnumerable<Account> Own => View.Accounts.Where(account => account.Kind != AccountKind.CreditCard);

    private string UserId => CurrentUser.From(User)!.Id;

    public void OnGet(string? melding, string? fout, long? put, string? amount)
    {
        View = reader.Read();
        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        if (View.PerLender.FirstOrDefault(one => one.Account.Id == put) is not { Account: { } account } found)
            return;

        var typed = found.Sum;
        if (!string.IsNullOrWhiteSpace(amount))
        {
            if (Dutch.TryAmount(amount, out var given) && given > 0m && given <= found.Sum)
                typed = given;
            else
                Notice = Host.Notice.Refused([$"Type an amount up to {Dutch.Euro(found.Sum)}, such as 35,00."]);
        }

        var sources = found.Loans.Select(View.ComesBackFrom).Distinct().ToList();
        Put = new PutBackWhat(account, found.Sum, typed, sources is [var only] ? only : null,
            View.What(found.Loans[0]));
    }

    public IActionResult OnPostBack(long transfer, long? loan, string? terug)
    {
        var view = reader.Read();
        if (view.Guesses.FirstOrDefault(guess => guess.Transfer.Row.Id == transfer) is not { } guess)
            return Refused(Changed, terug);

        var shares = Loans.Share(guess.Transfer.Amount, guess.Loans, loan);
        var before = new LoanUndo(shares.Select(share => loans.Snapshot(share.LoanId)).ToList());
        return Try(terug, () =>
        {
            loans.PutBack(transfer, shares, UserId);
            return Done($"Saved: {Dutch.Euro(shares.Sum(share => share.Amount))} came back on {Dutch.Date(guess.Transfer.Date)}.",
                before, terug);
        });
    }

    public IActionResult OnPostNotBack(long transfer, string? terug) => Decline(Loans.TransferKey(transfer),
        "Saved: this money did not pay a loan back. It stays a transfer.", terug);

    public IActionResult OnPostWasBorrowed(long payment, long transfer, string? terug)
    {
        var view = reader.Read();
        if (view.Earlier.FirstOrDefault(one => one.Payment.Id == payment && one.Transfer.Row.Id == transfer) is not { } found)
            return Refused(Changed, terug);

        return Try(terug, () =>
        {
            var id = loans.Borrow(payment, found.Payment.AccountId, found.Transfer.From, UserId);
            loans.PutBack(transfer, [(id, found.Transfer.Amount)], UserId);
            return Done($"Saved: {Dutch.Euro(found.Transfer.Amount)} was borrowed and has come back.", Made(id), terug);
        });
    }

    public IActionResult OnPostNotBorrowed(long payment, long transfer, string? terug) =>
        Decline(Loans.PairKey(payment, transfer), "Saved: this was not borrowed money. It is not proposed again.", terug);

    public IActionResult OnPostLent(long transfer, long? from, string? terug)
    {
        var view = reader.Read();
        if (view.FromTransfers.FirstOrDefault(guess => guess.Transfer.Row.Id == transfer) is not { } guess)
            return Refused(Changed, terug);

        return Try(terug, () =>
        {
            var id = loans.BorrowWithTransfer(transfer, guess.Transfer.From, Known(view, from, guess.Transfer.From), null,
                guess.Costs.Select(cost => cost.Id).ToList(), UserId);
            return Done($"Saved: {Dutch.Euro(guess.Transfer.Amount)} is borrowed from {view.Account(guess.Transfer.From)}.",
                Made(id), terug);
        });
    }

    public IActionResult OnPostNotLent(long transfer, string? terug) =>
        Decline(Loans.LentKey(transfer), "Saved: this transfer was not borrowed money. It is not proposed again.", terug);

    public IActionResult OnPostNamed(long? transfer, string? name, long? from, string? terug)
    {
        var view = reader.Read();
        if (view.Lendable.FirstOrDefault(one => one.Row.Id == transfer) is not { } moved)
            return Refused("Choose the transfer that was borrowed. Nothing is saved.", terug);

        var called = name?.Trim();
        if (string.IsNullOrEmpty(called) || called.Length > NameLength)
            return Refused($"Give a name of at most {NameLength} characters, such as Desk. Nothing is saved.", terug);

        return Try(terug, () =>
        {
            var id = loans.BorrowWithTransfer(moved.Row.Id, moved.From, Known(view, from, moved.From), called, [], UserId);
            return Done($"Saved: {Dutch.Euro(moved.Amount)} is borrowed from {view.Account(moved.From)} for {called}.",
                Made(id), terug);
        });
    }

    public IActionResult OnPostFrom(long loan, long? from, string? terug) => Change(loan, terug,
        "Saved: where it comes back from.",
        (view, lent) => loans.ComesBackFrom(loan, Known(view, from, lent.Lender)));

    public IActionResult OnPostStillComing(long loan, string? terug) => Change(loan, terug,
        "Saved: it is still expected back. Pennywise asks again in three months.",
        (view, _) => loans.StillComing(loan, view.Today));

    public IActionResult OnPostStaysCost(long loan, string? terug) => Change(loan, terug,
        "Saved: it stays a cost. The rest is no longer expected.", (view, _) => loans.StaysCost(loan, view.Today));

    public IActionResult OnPostExpect(long loan, string? terug) => Change(loan, terug,
        "Saved: the rest is expected back again.", (_, _) => loans.StaysCost(loan, null));

    public IActionResult OnPostTakeApart(long loan, string? terug) => Change(loan, terug,
        "Saved: this is no longer borrowed money. The payments and the transfers stay as they are.",
        (_, _) => loans.Unborrow(loan));

    public IActionResult OnPostUnlink(long transfer, string? terug)
    {
        var affected = loans.Book().Links
            .Where(link => link.TransactionId == transfer && link.Role == LoanRole.PutBack)
            .Select(link => loans.Snapshot(link.LoanId))
            .ToList();
        if (affected.Count == 0)
            return Refused(Changed, terug);

        loans.Unlink(transfer);
        return Done("Saved: this transfer pays nothing back.", new LoanUndo(affected), terug);
    }

    public IActionResult OnPostUndo(string? key, string? terug)
    {
        if (undos.Find(key) is not { } undo)
            return Refused("This answer can no longer be undone here. Nothing is changed.", terug);

        return Try(terug, () =>
        {
            foreach (var snapshot in undo.Loans)
                loans.Restore(snapshot, UserId);
            if (undo.Declined is { } declined)
                loans.Allow(declined);
            undos.Remove(key!);
            return To(notices.Add(new Notice(["Undone."])), terug);
        });
    }

    private static LoanUndo Made(long loanId) => new([new LoanSnapshot(loanId, null, [])]);

    private static long? Known(LoanView view, long? from, long lender) =>
        view.Accounts.Any(account => account.Id == from && account.Id != lender && account.Kind != AccountKind.CreditCard)
            ? from
            : null;

    private IActionResult Decline(string key, string said, string? terug)
    {
        loans.Decline(key, UserId);
        return Done(said, new LoanUndo([], key), terug);
    }

    private IActionResult Change(long loan, string? terug, string said, Action<LoanView, Lent> change)
    {
        var view = reader.Read();
        if (view.Loans.FirstOrDefault(lent => lent.Id == loan) is not { } lent)
            return Refused(Changed, terug);

        var before = new LoanUndo([loans.Snapshot(loan)]);
        change(view, lent);
        return Done(said, before, terug);
    }

    private IActionResult Try(string? terug, Func<IActionResult> save)
    {
        try
        {
            return save();
        }
        catch (InvalidOperationException refused)
        {
            return Refused(refused.Message, terug);
        }
    }

    private IActionResult Done(string said, LoanUndo before, string? terug)
    {
        var key = undos.Add(before);
        var back = Url.IsLocalUrl(terug) ? $"&terug={Uri.EscapeDataString(terug)}" : "";
        return To(notices.Add(new Notice([said]) { Undo = new PostedUndo($"{Path}?handler=Undo&key={key}{back}") }), terug);
    }

    private IActionResult Refused(string said, string? terug) => To(notices.Add(Host.Notice.Refused([said])), terug);

    private IActionResult To(string notice, string? terug) =>
        Redirect($"{(Url.IsLocalUrl(terug) ? terug : Path)}?melding={notice}");
}
