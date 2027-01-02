using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record KnownAccount(
    Account Account, AccountForm Form, bool IsBills, string? Kept, IReadOnlyList<Payment> Transfers, int Rules,
    IReadOnlyList<string> Purpose);

public sealed record OtherAccount(OwnAccountGuess Guess, AccountForm Form, IReadOnlyList<Payment> Payments);

[ExpiredForm]
public sealed partial class AccountsModel(
    TransactionStore store, BalanceStore balances, RuleStore rules, Users users, Importer importer, SavedNotices notices,
    BankNames names, BudgetStore budget, OpenQuestions open, AccountUndos undos, TimeProvider time) : PageModel
{
    public const string JointQuestion = "Does the money for bills wait on the joint account?";

    private long? _changed;

    private AccountForm? _typed;

    public string? Message { get; private set; }

    public bool Refused { get; private set; }

    public string? RefusedForm { get; private set; }

    public Notice? Notice { get; private set; }

    public long? Removing { get; private set; }

    public Account? Asked { get; private set; }

    public AccountForm Form { get; private set; } = new() { Owner = AccountForm.Joint };

    public IReadOnlyList<KnownAccount> Accounts { get; private set; } = [];

    public IReadOnlyList<OtherAccount> Others { get; private set; } = [];

    public Naming Naming { get; private set; } = Naming.None;

    public Account? Bills => Accounts.FirstOrDefault(known => known.IsBills)?.Account;

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public long? Change { get; private set; }

    public void OnGet(string? fout, string? melding, long? remove, long? look, string? undo, bool stays, long? change)
    {
        StaysOpen = stays;
        Change = change;
        Notice = notices.Find(melding);
        UndoKey = undos.Find(undo) is null ? null : undo;
        LookAt(look);
        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        Removing = remove;
        Read();
    }

    public IActionResult OnPost(AccountForm form, bool other)
    {
        var number = Account.Normalize(form.Number ?? "");
        var problem = form.Problem(users);
        if (problem is null && store.Accounts().Any(account => account.Number == number))
            problem = "This account number is already known. Nothing is saved.";

        if (problem is not null)
        {
            _typed = form;
            if (!other)
                Form = form;
            var refused = !other ? "account"
                : store.Accounts().Any(account => account.Number == number) ? null
                : $"other-{number}";
            return Refuse(problem, refused);
        }

        var before = AccountForm.Bills(store, balances);
        form.AddTo(store);
        var id = store.Accounts().Single(account => account.Number == number).Id;
        var transfers = importer.PlaceUnplaced().Values
            .Count(placement => placement is Placement.Transfer transfer && transfer.OtherAccountId == id);
        return Saved(before,
            [$"Saved: {form.Name.Trim()}. {OwnAccountsModel.Count(transfers, "payment")} placed as transfer."]);
    }

    public IActionResult OnPostChange(long id, AccountForm form)
    {
        if (store.Accounts().FirstOrDefault(account => account.Id == id) is not { } account)
            return Refuse("This account is not there any more. Nothing is saved.", null);

        form.Number = account.Number;
        if (form.Problem(users) is { } problem)
        {
            _changed = id;
            _typed = form;
            return Refuse(problem, $"change-{id}");
        }

        var before = AccountForm.Bills(store, balances);
        var placed = store.Payments();
        store.ChangeAccount(id, form.Name.Trim(), Enum.Parse<AccountKind>(form.Kind), form.Owner);
        return Saved(before, [$"Saved: {form.Name.Trim()}.", .. ChangedSince(placed)]);
    }

    public IActionResult OnPostRemove(long id)
    {
        var account = store.Accounts().FirstOrDefault(account => account.Id == id);
        var earlier = store.Payments();
        var transfers = TransfersTo(earlier, id).Select(payment => payment.Id).ToHashSet();
        var before = AccountForm.Bills(store, balances);
        var removedRules = RulesTo(rules.All(), id);
        if (account is null || !store.RemoveAccount(id, CurrentUser.From(User)!.Id))
            return Refuse("This account cannot be removed. Nothing is saved.", null);

        importer.PlaceUnplaced();
        var now = store.Payments();
        var affected = PlacedNow.Changed(earlier, now).Select(payment => payment.Id).Concat(transfers).ToHashSet();
        var said = PlacedNow.Say(now.Where(payment => affected.Contains(payment.Id)), store.Accounts(), budget.Lines());
        if (said.Count == 0)
            said.Add("0 payments are questions again");
        List<string> text = [$"Removed: {account.Name}. {said[0]}.", .. said.Skip(1).Select(one => $"{one}.")];
        if (removedRules > 0)
            text.Add($"{OwnAccountsModel.Count(removedRules, "rule")} to it removed too.");
        return Saved(before, text);
    }

    public IActionResult OnPostFamiliar(string? number, string? name)
    {
        var (saved, message) = names.NameAccount(number, name, CurrentUser.From(User)!.Id);
        return saved
            ? RedirectToPage(new { melding = notices.Add(new Notice([message])) })
            : Refuse(message, "familiar");
    }

    public IActionResult OnPostBills(long? bills, bool confirmed)
    {
        if (store.Accounts().FirstOrDefault(account => account.Id == bills && account.Kind != AccountKind.CreditCard)
            is not { } account)
            return Refuse("Choose an account from the list. Nothing is saved.", null);

        var before = AccountForm.Bills(store, balances);
        if (account.Kind == AccountKind.Joint && !confirmed && before?.Id != account.Id)
        {
            Asked = account;
            Read();
            return Page();
        }

        var placed = store.Payments();
        store.ChooseBillsAccount(account.Id);
        return Saved(before, [$"Saved: the money for bills waits on {account.Name}.", .. ChangedSince(placed)],
            tellChange: false);
    }

    private PageResult Refuse(string message, string? form)
    {
        Message = message;
        Refused = true;
        RefusedForm = form;
        Read();
        return Page();
    }

    private RedirectToPageResult Saved(Account? before, List<string> lines, bool tellChange = true)
    {
        if (tellChange && AccountForm.BillsChange(before, AccountForm.Bills(store, balances)) is { } change)
            lines.Add(change);
        return RedirectToPage(new { melding = notices.Add(new Notice(lines)) });
    }

    private IEnumerable<string> ChangedSince(IReadOnlyList<Payment> before) =>
        PlacedNow.Say(PlacedNow.Changed(before, store.Payments()), store.Accounts(), budget.Lines())
            .Select(said => $"{said}.");

    private static List<Payment> TransfersTo(IReadOnlyList<Payment> payments, long id) =>
        payments.Where(payment => payment.Parts.Any(part => part.OtherAccountId == id))
            .OrderByDescending(payment => payment.Transaction.Date)
            .ToList();

    private static int RulesTo(IReadOnlyList<Rule> all, long id) =>
        all.Count(rule => rule.Target is RuleTarget.Transfer transfer && transfer.AccountId == id);

    private void Read()
    {
        Owners = AccountForm.Owners(users);
        Naming = names.Read();
        var accounts = store.Accounts();
        var payments = store.Payments();
        var all = rules.All();
        var bills = balances.BillsAccount;
        ReadPurposes(accounts, payments);
        Accounts = accounts
            .Select(account => new KnownAccount(
                account,
                account.Id == _changed
                    ? _typed!
                    : new AccountForm
                    {
                        Number = account.Number,
                        Name = account.Name,
                        Kind = account.Kind.ToString(),
                        Owner = account.Owner,
                    },
                account.Id == bills,
                payments.Any(payment => payment.AccountId == account.Id)
                    ? "Its own statement was imported, so it cannot be removed."
                    : balances.EverTyped(account.Id)
                        ? "A balance was typed for it, so it cannot be removed."
                        : null,
                TransfersTo(payments, account.Id),
                RulesTo(all, account.Id),
                PurposeLines(account, payments)))
            .ToList();

        var stored = payments
            .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
            .ToList();
        Others = store.NotOwnAccounts()
            .Where(number => accounts.All(account => account.Number != number))
            .Select(number =>
            {
                var guess = OwnAccounts.Summarize(stored, number);
                var form = _typed is not null && Account.Normalize(_typed.Number ?? "") == number
                    ? _typed
                    : new AccountForm
                    {
                        Number = number,
                        Name = guess.Name,
                        Kind = guess.Kind.ToString(),
                        Owner = AccountForm.Joint,
                    };
                return new OtherAccount(guess, form, payments
                    .Where(payment => Account.Normalize(payment.Transaction.CounterAccount) == number)
                    .OrderByDescending(payment => payment.Transaction.Date)
                    .ToList());
            })
            .OrderByDescending(entry => entry.Guess.Payments)
            .ThenBy(entry => entry.Guess.Number, StringComparer.Ordinal)
            .ToList();
    }
}
