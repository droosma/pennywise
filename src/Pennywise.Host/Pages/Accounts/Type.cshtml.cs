using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Accounts;

public sealed record BalanceField(Account Account, decimal? Counted, string? Typed, bool Wrong);

[ExpiredForm]
public sealed class TypeModel(
    TransactionStore store, BalanceStore balances, AccountBalances counted, SavedNotices notices, AccountUndos undos,
    TimeProvider time) : PageModel
{
    public const string NotAnAmount = "This is not an amount. Type for example 1.234,50.";

    public IReadOnlyList<BalanceField> Fields { get; private set; } = [];

    public string Date { get; private set; } = "";

    public DateOnly CountedOn { get; private set; }

    public string? Error { get; private set; }

    public Notice? Notice { get; private set; }

    public long? Focus { get; private set; }

    public void OnGet(long? rekening, string? fout)
    {
        Notice = fout == "verlopen" ? Notice.Expired : null;
        Focus = rekening;
        Show(BudgetForms.Input(BudgetForms.Today(time)), new Dictionary<long, string?>(), []);
    }

    public IActionResult OnPostCount(string? date, Dictionary<long, string?>? amounts)
    {
        amounts ??= [];
        if (Day(date) is null)
            Error = "Choose a date that is not after today.";

        Show(date, amounts, []);
        return Page();
    }

    public IActionResult OnPost(string? date, Dictionary<long, string?>? amounts)
    {
        amounts ??= [];
        var accounts = store.Accounts();
        var userId = CurrentUser.From(User)!.Id;
        var day = Day(date);
        var wrong = new HashSet<long>();
        var typed = new List<Balance>();
        foreach (var account in accounts)
        {
            if (BudgetForms.Clean(amounts.GetValueOrDefault(account.Id)) is not { } text)
                continue;
            if (Dutch.TryAmount(text, out var amount))
                typed.Add(new Balance(account.Id, day ?? default, amount, userId));
            else
                wrong.Add(account.Id);
        }

        Error = day is null ? "Choose a date that is not after today."
            : wrong.Count > 0 ? NotAnAmount
            : typed.Count == 0 ? "Type at least one balance."
            : null;
        if (Error is not null)
        {
            Focus = accounts.FirstOrDefault(account => wrong.Contains(account.Id))?.Id;
            Show(date, amounts, wrong);
            return Page();
        }

        var ids = balances.AddAll(typed);
        var what = typed is [var only]
            ? $"the balance of {accounts.Single(account => account.Id == only.AccountId).Name}"
            : $"{typed.Count} balances";
        var on = Dutch.Date(day!.Value);
        var undo = undos.Add(() =>
        {
            balances.Remove(ids, userId);
            return $"Undone: {what} of {on} {(ids.Count == 1 ? "is" : "are")} removed.";
        });

        return RedirectToPage("/Accounts/Index",
            new { melding = notices.Add(new Notice([$"Saved: {what} of {on}."])), undo });
    }

    private DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, BudgetForms.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date <= BudgetForms.Today(time)
            ? date
            : null;

    private void Show(string? date, IReadOnlyDictionary<long, string?> amounts, HashSet<long> wrong)
    {
        Date = date ?? "";
        CountedOn = Day(date) ?? BudgetForms.Today(time);
        var payments = store.Payments();
        Fields = store.Accounts()
            .Select(account => new BalanceField(
                account,
                counted.On(account, payments, CountedOn)?.Amount,
                amounts.GetValueOrDefault(account.Id),
                wrong.Contains(account.Id)))
            .ToList();
    }
}
