using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Accounts;

public sealed record TypedRow(long Id, BalanceCheck Check, string Who, DateOnly EnteredOn);

public sealed record AccountRow(
    AccountYear Year, string Role, IReadOnlyList<TypedRow> Typed, IReadOnlyList<Payment> Transfers);

[ExpiredForm]
public sealed class IndexModel(
    TransactionStore store, BalanceStore balances, AccountBalances counted, BudgetStore budget, Users users, SavedNotices notices,
    AccountUndos undos, BankNames names, TimeProvider time, LoanReader lending) : PageModel
{
    public Overview Overview { get; private set; } = null!;

    public IReadOnlyList<AccountRow> Rows { get; private set; } = [];

    public Naming Naming { get; private set; } = Naming.None;

    public Notice? Notice { get; private set; }

    public IReadOnlyDictionary<long, decimal> Lent { get; private set; } = new Dictionary<long, decimal>();

    public long? Open { get; private set; }

    public bool Running => Overview.Year == BudgetForms.Today(time).Year;

    public void OnGet(int? jaar, long? open, string? melding, string? undo, string? fout)
    {
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        Open = open;
        Overview = counted.Overview(jaar, BudgetForms.Today(time));
        if (Notice is not null && undos.Find(undo) is not null)
            Notice = Notice with
            {
                Undo = new PostedUndo("/rekeningen?handler=Undo",
                    new Dictionary<string, string> { ["key"] = undo!, ["jaar"] = $"{Overview.Year}" }),
            };
        Naming = names.Read();
        Lent = lending.Read().PerLender.ToDictionary(one => one.Account.Id, one => one.Sum);

        var payments = store.Payments().ToDictionary(payment => payment.Id);
        var typed = balances.Typed();
        var who = users.All().ToDictionary(user => user.Id, user => user.Person ?? Settings.AccessModel.Name(user.Name));
        var bills = balances.BillsAccount;
        var purposes = store.Purposes();
        var lines = budget.Lines();
        Rows = Overview.Accounts.Select(year =>
        {
            var own = typed.Where(balance => balance.Balance.AccountId == year.Account.Id).Reverse().ToList();
            var checks = year.Checks.ToList();
            return new AccountRow(
                year,
                Role(year.Account, bills, purposes.FirstOrDefault(purpose => purpose.AccountId == year.Account.Id), lines),
                own.Select((balance, index) => new TypedRow(
                    balance.Id,
                    checks[index],
                    Name(who, balance.Balance.UserId),
                    DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(balance.EnteredAt, time.LocalTimeZone).DateTime))).ToList(),
                year.Transfers.Select(movement => payments[movement.PaymentId])
                    .OrderByDescending(payment => payment.Transaction.Date)
                    .ToList());
        }).ToList();
    }

    public IActionResult OnPostRemove(long id, int? jaar)
    {
        if (balances.Typed().FirstOrDefault(typed => typed.Id == id) is not { } found)
            return Said(Notice.Refused(["This balance is already removed. Nothing is changed."]), jaar);

        var name = store.Accounts().Single(account => account.Id == found.Balance.AccountId).Name;
        var text = $"the balance of {name} of {Dutch.Date(found.Balance.Date)}";
        balances.Remove([id], CurrentUser.From(User)!.Id);
        var key = undos.Add(() =>
        {
            balances.PutBack([id]);
            return $"Undone: {text} is back.";
        });

        return Said(new Notice([$"Removed: {text}, {Dutch.BalanceText(found.Balance.Amount)}."]), jaar, key, found.Balance.AccountId);
    }

    public IActionResult OnPostUndo(string? key, int? jaar)
    {
        if (undos.Find(key) is not { } undo)
            return Said(Notice.Refused(["This can no longer be undone here. Nothing is changed."]), jaar);

        undos.Remove(key!);
        return Said(new Notice([undo()]), jaar);
    }

    private RedirectToPageResult Said(Notice notice, int? jaar, string? undo = null, long? open = null) =>
        RedirectToPage(new { jaar, melding = notices.Add(notice), undo, open });

    private static string Name(IReadOnlyDictionary<string, string> who, string userId) =>
        who.GetValueOrDefault(userId) is { Length: > 0 } name ? name : userId;

    private static string Role(Account account, long? bills, AccountPurpose? purpose, IReadOnlyList<BudgetLine> lines) =>
        account.Kind == AccountKind.Joint ? "pays the bills"
        : account.Kind == AccountKind.CreditCard
            ? account.Owner == AccountForm.Joint ? "credit card" : $"credit card of {account.Owner}"
        : account.Id == bills ? "the money for yearly bills waits here"
        : purpose is { LineIds.Count: 0 } ? "only for saving"
        : purpose is not null ? $"for {AccountWords.Lines(purpose.LineIds, lines)}"
        : account.Kind == AccountKind.Personal ? account.Owner
        : "";

    public static bool AsksPurpose(AccountRow row) => row.Role.Length == 0 && row.Year.Account.Kind == AccountKind.Pot;
}
