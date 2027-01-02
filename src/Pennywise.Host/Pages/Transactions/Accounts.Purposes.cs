using Microsoft.AspNetCore.Mvc;
using Pennywise.Core;

namespace Pennywise.Host.Pages.Transactions;

public sealed record LineBox(long Id, string Name, bool Chosen);

public sealed record PurposeForm(Account Account, IReadOnlyList<LineBox> Fitting, IReadOnlyList<LineBox> Other);

public sealed record AskedPurpose(PurposeForm Form, IReadOnlyList<Payment> Transfers);

public sealed record Preview(Account Account, IReadOnlyList<long> LineIds, IReadOnlyList<string> Text, IReadOnlyList<Payment> Counting);

public sealed record ShopRow(Shop Shop, string Name);

public sealed record ShopLine(long Id, string Name, string Group, string? Person, string Owner, bool Own);

public sealed record Looking(HeldPayments Held, IReadOnlyList<ShopRow> Shops, IReadOnlyList<ShopLine> Lines);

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
        var names = AccountWords.Lines(chosen.Select(line => line.Id).ToList(), budget.Lines());
        if (before is not null && after is not null && before.LineIds.SequenceEqual(after.LineIds))
        {
            var already = after.LineIds.Count == 0 ? "only for saving" : $"for {names}";
            return RedirectToPage(new
            {
                melding = notices.Add(new Notice([$"Nothing is changed: {account.Name} is already {already}."])),
            });
        }

        var ownFrom = AccountPurposes.OwnFrom(store.Payments(), id);
        var ownStatement = AccountWords.OwnStatement(account.Name, ownFrom);
        if (after is { LineIds.Count: > 0 } && !confirmed)
        {
            var counted = Counted(after);
            List<string> preview = ownFrom is not null && counted.Count == 0
                ? [AccountWords.OwnPayments(account.Name, names)]
                : [string.Join(" ", AccountWords.Counts(counted, id, names, saved: false))];
            if (chosen.Count > 1)
                preview.Add("Each transfer is divided over these lines by the budgeted amounts.");
            if (ownStatement is not null && !(ownFrom is not null && counted.Count == 0))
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
            _ when ownFrom is not null && Counted(after).Count == 0 => [$"Saved: {AccountWords.OwnPayments(account.Name, what)}"],
            _ => [$"Saved: {account.Name} is for {what}.", .. AccountWords.Counts(Counted(after), id, what, saved: true)],
        };
        if (after is { LineIds.Count: > 0 } && ownStatement is not null && !(ownFrom is not null && Counted(after).Count == 0))
            said.Add(ownStatement);

        return SavedWithUndo(said, () =>
        {
            if (!store.Accounts().Any(known => known.Id == id && known.Number == account.Number))
                return $"Not undone: {account.Name} is removed. Nothing is changed.";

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
        var lines = AccountWords.Lines(held.LineIds, budget.Lines());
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
        });
    }

    public IActionResult OnPostShop(long id, List<long> payment, string? choice)
    {
        var held = open.Held().FirstOrDefault(found => found.Account.Id == id);
        var known = held is null ? [] : AccountShops.Of(held.Payments);
        var shops = payment.Distinct()
            .Select(chosen => known.FirstOrDefault(found => found.Payments.Any(one => one.Id == chosen)))
            .OfType<Shop>()
            .Distinct()
            .ToList();
        if (held is null || (payment.Count > 0 && shops.Count != payment.Distinct().Count()))
            return Refuse("These payments are already answered. Nothing is saved.", null);
        if (shops.Count == 0)
        {
            LookAt(id);
            return Refuse("Tick a shop first. Nothing is saved.", null);
        }

        var lines = budget.Lines();
        var line = choice?.StartsWith("line:", StringComparison.Ordinal) == true && long.TryParse(choice[5..], out var id2)
            ? id2
            : (long?)null;
        RuleTarget? target = choice == "outside" ? new RuleTarget.Outside($"Paid from {held.Account.Name}")
            : lines.Any(one => one.Id == line) ? new RuleTarget.Lines([line!.Value])
            : null;
        if (target is null)
        {
            LookAt(id);
            return Refuse("Choose a budget line first. Nothing is saved.", null);
        }

        var userId = CurrentUser.From(User)!.Id;
        var usual = held.LineIds is [var only] && only == line;
        var groups = shops
            .Select(shop => (
                Answers: (IReadOnlyList<(long TransactionId, Placement Placement)>)shop.Payments
                    .Select(one => (one.Id, target is RuleTarget.Outside outside
                        ? (Placement)new Placement.Outside(outside.Reason)
                        : new Placement.OnLines([(line!.Value, one.Transaction.Amount)])))
                    .ToList(),
                Rule: usual ? null : AccountShops.RuleFor(
                    shop, target is RuleTarget.Outside ? new RuleTarget.Outside("Chosen for this shop") : target)))
            .ToList();
        if (store.Answer(groups, userId) is not { } answered)
            return Refuse("These payments are already answered. Nothing is saved.", null);

        importer.PlaceUnplaced();
        var saved = store.Payments();
        var answers = groups.Zip(answered, (group, result) =>
        {
            var ids = group.Answers.Select(answer => answer.TransactionId).ToHashSet();
            var made = result.Rule?.Id;
            return (AsSaved: saved
                .Where(one => ids.Contains(one.Id) || (made is not null && one.Parts.Any(part => part.RuleId == made)))
                .ToList(), result.Rule);
        }).ToList();
        var count = groups.Sum(group => group.Answers.Count);

        var naming = names.Read();
        var title = shops.Count == 1 ? naming.Of(shops[0].Latest.Transaction).Title : $"{shops.Count} shops";
        var where = line is { } placed && target is RuleTarget.Lines
            ? $"on {AccountWords.Lines([placed], lines)}"
            : "not in the budget";
        List<string> said = [$"Saved: {OwnAccountsModel.Count(count, "payment")} of {title} {(count == 1 ? "is" : "are")} {where}."];
        var ruled = answers.Count(answer => answer.Rule is not null);
        if (ruled > 0)
        {
            var whose = shops.Count == 1 ? title : ruled == shops.Count ? "each of these shops" : $"{ruled} of these {shops.Count} shops";
            said.Add($"A rule does the same for later payments of {whose}.");
        }

        return SavedWithUndo(said, () =>
        {
            var undone = answers.Count(answer => store.Undo(answer.AsSaved, answer.Rule) is not null);
            return undone == 0 ? "Not undone: somebody changed a payment of this answer after it. Nothing is changed."
                : undone < answers.Count ? "Only a part is undone: somebody changed a payment of this answer after it."
                : $"Undone: the payments of {title} are not placed again.";
        }, id);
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
        var expected = payments.Select(payment => payment.Id).Except(open.NotExpected().Select(payment => payment.Id)).ToHashSet();
        return AccountPurposes.Counted(payments, accounts, [purpose], budget.Lines(), balances.BillsAccount, store.Linked(),
            expected)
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
            words.Lines.Where(line => held.LineIds.Contains(line.Id) || line.StoppedFrom is null)
                .Select(line => new ShopLine(line.Id, words.Named(line), line.Group, words.Person(line),
                    line.Owner == BudgetView.Joint ? "Joint" : words.Person(line)!, held.LineIds.Contains(line.Id)))
                .ToList());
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
        ToAsk = AccountPurposes.ToAsk(open.NotExpected(), accounts, _purposes, balances.BillsAccount)
            .Where(_ => _lines.Count > 0)
            .Select(account => new AskedPurpose(FormFor(account), AccountPurposes.Transfers(payments, accounts, account.Id)))
            .ToList();
    }
}
