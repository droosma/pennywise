using Microsoft.AspNetCore.Mvc;
using Pennywise.Core;

namespace Pennywise.Host.Pages.Transactions;

public sealed record LineBox(long Id, string Name, bool Chosen);

public sealed record PurposeForm(Account Account, IReadOnlyList<LineBox> Fitting, IReadOnlyList<LineBox> Other);

public sealed record AskedPurpose(PurposeForm Form, IReadOnlyList<Payment> Transfers);

public sealed record Preview(Account Account, IReadOnlyList<long> LineIds, IReadOnlyList<string> Text, IReadOnlyList<Payment> Counting);

public sealed record ShopRow(Shop Shop, string Name);

public sealed record Looking(HeldPayments Held, IReadOnlyList<ShopRow> Shops, IReadOnlyList<(long Id, string Name)> Lines,
    IReadOnlyList<(long Id, string Name)> Others);

public sealed partial class AccountsModel
{
    private IReadOnlyList<BudgetLine> _lines = [];

    private IReadOnlyList<AccountPurpose> _purposes = [];

    public Preview? Shown { get; private set; }

    public Looking? Look { get; private set; }

    public string? UndoKey { get; private set; }

    public IReadOnlyList<AskedPurpose> ToAsk { get; private set; } = [];

    public IReadOnlyList<HeldPayments> Held { get; private set; } = [];

    public string Lines(IReadOnlyList<long> ids) => AccountWords.Lines(ids, _lines);

    public IActionResult OnPostPurpose(long id, List<long> lines, bool saving, bool remove, bool confirmed)
    {
        var before = store.Purposes().FirstOrDefault(purpose => purpose.AccountId == id);
        var found = remove && before is not null
            ? store.Accounts().FirstOrDefault(account => account.Id == id)
            : Purposeful(id);
        if (found is not { } account)
            return Refuse("This account cannot have a budget line. Nothing is saved.", null);

        var chosen = budget.Lines().Where(line => lines.Contains(line.Id) && line.Kind != LineKind.Refund).ToList();
        if (!remove && !saving && chosen.Count == 0)
            return Refuse($"Choose a budget line for {account.Name}, or Only for saving. Nothing is saved.", null);

        var after = remove ? null : new AccountPurpose(id, saving ? [] : chosen.Select(line => line.Id).Order().ToList());
        var names = AccountWords.And(chosen.OrderBy(line => line.Id).Select(line => line.Title).ToList());
        if (before is not null && after is not null && before.LineIds.SequenceEqual(after.LineIds))
        {
            var already = after.LineIds.Count == 0 ? "only for saving" : $"for {names}";
            return RedirectToPage(new
            {
                melding = notices.Add(new Notice([$"Nothing is changed: {account.Name} is already {already}."])),
            });
        }

        var ownStatement = AccountWords.OwnStatement(account.Name, AccountPurposes.OwnFrom(store.Payments(), id));
        if (after is { LineIds.Count: > 0 } && !confirmed)
        {
            var counted = Counted(after);
            List<string> preview = [string.Join(" ", AccountWords.Counts(counted, id, names, saved: false))];
            if (chosen.Count > 1)
                preview.Add("Each transfer is divided over these lines by the budgeted amounts.");
            if (ownStatement is not null)
                preview.Add(ownStatement);
            Shown = new Preview(account, after.LineIds, preview, counted);
            Read();
            return Page();
        }

        var userId = CurrentUser.From(User)!.Id;
        var placedBefore = PlacedOf(id);
        store.SetPurpose(id, after, userId);
        importer.PlaceUnplaced();
        var openAgain = placedBefore.Except(PlacedOf(id)).Count();
        var (what, rows) = AccountWords.Short(
            after is { LineIds.Count: > 0 } ? after.LineIds : before?.LineIds ?? [], budget.Lines());
        List<string> said = after switch
        {
            null => [$"Saved: {account.Name} is not for a budget line any more. Its transfers count on no line."],
            { LineIds.Count: 0 } when before is not { LineIds.Count: > 0 } =>
                [$"Saved: {account.Name} is only for saving. {AccountWords.OnlySaving(account.Name, null, openAgain)}"],
            { LineIds.Count: 0 } => [$"Saved: {account.Name} is only for saving.", AccountWords.OnlySaving(account.Name, what, openAgain)],
            _ => [$"Saved: {account.Name} is for {what}.", .. AccountWords.Counts(Counted(after), id, what, saved: true)],
        };
        if (after is { LineIds.Count: > 0 } && ownStatement is not null)
            said.Add(ownStatement);

        return SavedWithUndo(said, () =>
        {
            var now = store.Purposes().FirstOrDefault(purpose => purpose.AccountId == id);
            var same = after is null ? now is null : now is not null && now.LineIds.SequenceEqual(after.LineIds);
            if (!same)
                return "Not undone: the answer for this account changed after it. Nothing is changed.";

            store.SetPurpose(id, before, userId);
            importer.PlaceUnplaced();
            return $"Undone: the answer for {account.Name} is as it was before.";
        }, rows: after is null ? null : rows);
    }

    public IActionResult OnPostShops(long id, string? answer)
    {
        var held = open.Held().FirstOrDefault(found => found.Account.Id == id);
        if (held is null || answer is not ("all" or "no") || (answer == "all" && held.LineIds.Count != 1))
            return Refuse("This question is already answered. Nothing is saved.", null);

        var userId = CurrentUser.From(User)!.Id;
        var name = held.Account.Name;
        var answered = answer == "all" ? ShopsAnswer.All : ShopsAnswer.No;
        store.AnswerShops(id, answered, userId);
        var placed = importer.PlaceUnplaced().Keys.Intersect(held.Payments.Select(payment => payment.Id)).Count();
        var (lines, rows) = AccountWords.Short(held.LineIds, budget.Lines());
        var text = answer == "all"
            ? $"Saved: {OwnAccountsModel.Count(placed, "payment")} of {name} {(placed == 1 ? "is" : "are")} on {lines}. " +
                $"Later payments of {name} go there by themselves."
            : $"Saved: nothing of {name} is placed by itself. Its payments are ordinary questions.";

        return SavedWithUndo([text], () =>
        {
            var now = store.Purposes().FirstOrDefault(purpose => purpose.AccountId == id);
            if (now is null || now.Shops != answered || !now.LineIds.SequenceEqual(held.LineIds))
                return "Not undone: the answer for this account changed after it. Nothing is changed.";

            store.AnswerShops(id, ShopsAnswer.Unanswered, userId);
            return $"Undone: Pennywise asks again about the payments of {name}.";
        }, rows: answer == "all" ? rows : null);
    }

    public IActionResult OnPostShop(long id, long payment, string? choice, long? another)
    {
        var held = open.Held().FirstOrDefault(found => found.Account.Id == id);
        var shop = held is null ? null
            : AccountShops.Of(held.Payments).FirstOrDefault(found => found.Payments.Any(one => one.Id == payment));
        if (held is null || shop is null)
            return Refuse("These payments are already answered. Nothing is saved.", null);

        var lines = budget.Lines();
        var line = choice == "another" ? another
            : choice?.StartsWith("line:", StringComparison.Ordinal) == true && long.TryParse(choice[5..], out var id2) ? id2
            : null;
        RuleTarget? target = choice == "outside" ? new RuleTarget.Outside($"Paid from {held.Account.Name}")
            : lines.Any(known => known.Id == line) ? new RuleTarget.Lines([line!.Value])
            : null;
        if (target is null)
        {
            LookAt(id);
            return Refuse("Choose a budget line first. Nothing is saved.", null);
        }

        var placements = shop.Payments
            .Select(one => (one.Id, target is RuleTarget.Outside outside
                ? (Placement)new Placement.Outside(outside.Reason)
                : new Placement.OnLines([(line!.Value, one.Transaction.Amount)])))
            .ToList();
        var usual = held.LineIds is [var only] && only == line;
        var rule = usual ? null : AccountShops.RuleFor(
            shop, target is RuleTarget.Outside ? new RuleTarget.Outside("Chosen for this shop") : target);
        var userId = CurrentUser.From(User)!.Id;
        if (store.Answer(placements, rule, userId) is not { } answered)
            return Refuse("These payments are already answered. Nothing is saved.", null);

        importer.PlaceUnplaced();
        var ids = placements.Select(placement => placement.Id).ToHashSet();
        var made = answered.Rule?.Id;
        var asSaved = store.Payments()
            .Where(one => ids.Contains(one.Id) || (made is not null && one.Parts.Any(part => part.RuleId == made)))
            .ToList();
        var naming = names.Read();
        var title = naming.Of(shop.Latest.Transaction).Title;
        var where = line is { } chosen && target is RuleTarget.Lines
            ? $"on {lines.Single(known => known.Id == chosen).Title}"
            : "not in the budget";
        List<string> said = [$"Saved: {OwnAccountsModel.Count(ids.Count, "payment")} of {title} {(ids.Count == 1 ? "is" : "are")} {where}."];
        if (rule is not null)
            said.Add($"A rule does the same for later payments of {title}.");

        return SavedWithUndo(said, () => store.Undo(asSaved, answered.Rule) is null
            ? "Not undone: somebody changed a payment of this answer after it. Nothing is changed."
            : $"Undone: the payments of {title} are not placed again.", id);
    }

    public IActionResult OnPostUndo(string? key)
    {
        if (undos.Find(key) is not { } undo)
        {
            var gone = notices.Add(new Notice(["This answer can no longer be undone here. Nothing is changed."]));
            return RedirectToPage(new { melding = gone });
        }

        undos.Remove(key!);
        return RedirectToPage(new { melding = notices.Add(new Notice([undo()])) });
    }

    private IReadOnlyList<Payment> Counted(AccountPurpose purpose)
    {
        var payments = store.Payments();
        var accounts = store.Accounts();
        var transfers = AccountPurposes.Counting(payments, accounts, purpose.AccountId).Select(payment => payment.Id).ToHashSet();
        return AccountPurposes.Counted(payments, accounts, [purpose], budget.Lines(), balances.BillsAccount, store.Linked())
            .Where(payment => transfers.Contains(payment.Id))
            .ToList();
    }

    private List<long> PlacedOf(long accountId) => store.Payments()
        .Where(payment => payment.AccountId == accountId && payment.Parts.Count > 0)
        .Select(payment => payment.Id)
        .ToList();

    private Account? Purposeful(long id) => store.Accounts().FirstOrDefault(account =>
        account.Id == id && AccountPurposes.CanHaveOne(account, balances.BillsAccount));

    private RedirectToPageResult SavedWithUndo(
        IReadOnlyList<string> text, Func<string> undo, long? look = null, NoticeRows? rows = null)
    {
        var key = undos.Add(undo);
        var still = look is { } id && open.Held().Any(held => held.Account.Id == id) ? look : null;
        return RedirectToPage(new { melding = notices.Add(new Notice(text) { Rows = rows }), undo = key, look = still });
    }

    private void LookAt(long? id)
    {
        if (open.Held().FirstOrDefault(found => found.Account.Id == id) is not { } held)
            return;

        var lines = budget.Lines();
        var words = new PlacementWords(lines, store.Accounts(), AccountForm.Owners(users), names.Read());
        Look = new Looking(
            held,
            AccountShops.Of(held.Payments)
                .Select(shop => new ShopRow(shop, words.Read(shop.Latest.Transaction).Title))
                .ToList(),
            words.Lines.Where(line => held.LineIds.Contains(line.Id)).Select(line => (line.Id, line.Title)).ToList(),
            words.Lines.Where(line => !held.LineIds.Contains(line.Id) && line.StoppedFrom is null)
                .Select(line => (line.Id, words.Line(line.Id))).ToList());
    }

    public PurposeForm FormFor(Account account)
    {
        var words = new PlacementWords(_lines, store.Accounts(), AccountForm.Owners(users), Naming);
        var chosen = _purposes.FirstOrDefault(purpose => purpose.AccountId == account.Id)?.LineIds ?? [];
        var offered = words.Lines
            .Where(line => line.Kind != LineKind.Refund && (line.StoppedFrom is null || chosen.Contains(line.Id)))
            .ToList();
        var fitting = Fits.NamedAfter(offered, account.Name).Select(line => line.Id).Concat(chosen).ToHashSet();
        LineBox Box(BudgetLine line) => new(line.Id, words.Line(line.Id), chosen.Contains(line.Id));
        return new PurposeForm(
            account,
            offered.Where(line => fitting.Contains(line.Id)).Select(Box).ToList(),
            offered.Where(line => !fitting.Contains(line.Id)).Select(Box).ToList());
    }

    public bool CanHaveLine(Account account) => AccountPurposes.CanHaveOne(account, balances.BillsAccount);

    public AccountPurpose? PurposeOf(Account account) => _purposes.FirstOrDefault(purpose => purpose.AccountId == account.Id);

    public IReadOnlyList<string> PurposeLines(Account account, IReadOnlyList<Payment> payments)
    {
        if (PurposeOf(account) is not { LineIds.Count: > 0 } purpose)
            return [];

        if (!CanHaveLine(account))
            return
            [
                $"{account.Name} was for {Lines(purpose.LineIds)}. The joint account and the account for bills " +
                    "cannot be for a budget line, so this answer does nothing now.",
            ];

        List<string> text = [$"{account.Name} is for {Lines(purpose.LineIds)}."];
        if (AccountWords.OwnStatement(account.Name, AccountPurposes.OwnFrom(payments, account.Id)) is { } own)
            text.Add(own);

        return text;
    }

    private void ReadPurposes(IReadOnlyList<Account> accounts, IReadOnlyList<Payment> payments)
    {
        _lines = budget.Lines();
        _purposes = store.Purposes();
        Held = open.Held();
        ToAsk = AccountPurposes.ToAsk(payments, accounts, _purposes, balances.BillsAccount)
            .Where(_ => _lines.Count > 0)
            .Select(account => new AskedPurpose(FormFor(account), AccountPurposes.Transfers(payments, accounts, account.Id)))
            .ToList();
    }
}
