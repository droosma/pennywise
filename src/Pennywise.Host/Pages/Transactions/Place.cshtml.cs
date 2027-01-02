using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class PlaceModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer, SavedNotices notices,
    BankNames names, DepositReader deposits, PlacedAnswers placed, LoanStore loans)
    : AnswerPageModel(store, budget, rules, users, importer, names, deposits, loans)
{
    private const string Changed =
        "This payment was placed differently in the meantime, so nothing is saved. Below is how it is placed now.";

    private readonly RuleStore _rules = rules;

    private readonly BudgetStore _budget = budget;

    private readonly LoanStore _loans = loans;

    private Payment _payment = null!;

    private bool _ownAccount;

    public Question Question { get; private set; } = null!;

    public string? Message { get; private set; }

    public Notice? Notice { get; private set; }

    public string Back { get; private set; } = "/transacties";

    public Payment Payment => _payment;

    public bool OwnAccount => _ownAccount;
    public string? PaidWith
    {
        get
        {
            var accounts = Store.Linked()
                .Where(link => link.PaymentId == _payment.Id)
                .Select(link => Words.Account(link.AccountId))
                .Distinct()
                .ToList();
            if (accounts.Count == 0 || !_payment.Parts.Any(part => part.LineId is not null))
                return null;

            var named = string.Join(" and ", accounts);
            return _payment.Transaction.Amount < 0 ? $"Paid with money from {named}" : $"Moved to {named}";
        }
    }

    public override string? Seen => string.Join(';', _payment.Parts);

    protected override bool ProposesLoan => _payment.Parts.Count == 0;

    public override string? ReturnTo => Back;

    public override string NoRule => _ownAccount
        ? "Pennywise recognises the own account and sees such payments as a transfer. A rule does not change that."
        : base.NoRule;

    public IActionResult OnGet(long id, string? terug, string? fout, bool split, string? melding)
    {
        if (!Load(id, terug))
            return Missing();
        if (_payment.Parts.FirstOrDefault(part => part.Event is not null)?.Event is { } held)
            return Redirect(PaymentRows.EventUrl(held.Id));

        Notice = notices.Find(melding);

        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        var answer = Current();
        if (split && answer.Lines.Count > 1)
        {
            answer.Parts = _payment.Parts.ToDictionary(
                part => part.LineId!.Value, part => (string?)BudgetForms.Input(Math.Abs(part.Amount)));
            Active = new Card(Question, answer, null, answer.Lines.Order().ToList(), null);
        }
        else
        {
            Active = new Card(Question, answer, null, [], null);
        }

        return Page();
    }

    public IActionResult OnPost(long id, string? terug, string? seen, Answer answer)
    {
        if (!Load(id, terug))
            return Missing();

        if ((seen ?? "") != Seen)
            return Stale(id);

        if (AsksForMoreLines(Question, answer))
            return Page();

        if (Read(Question, answer) is not var (target, placements))
            return Page();

        var (rule, replaces) = NewRule(Question, target, answer.Always);
        var previous = _payment.Parts.Select(part => part.RuleId).FirstOrDefault(ruleId => ruleId is not null);
        var before = _loans.Book().LoanOf(id) is { } known ? _loans.Snapshot(known) : null;
        if (Store.CorrectAndKeep(_payment, placements[0].Placement, rule, UserId) is not { } correction)
        {
            Load(id, terug);
            return Stale(id);
        }

        var borrowed = ApplyLoan(Question, answer, target);
        var after = _loans.Book().LoanOf(id);
        return Saved(id, target, rule, replaces, previous, correction, borrowed,
            before ?? (after is { } made ? new LoanSnapshot(made, null, []) : null));
    }

    public IActionResult OnPostUndo(long id, string? key, string? terug)
    {
        if (!Load(id, terug))
            return Missing();

        IReadOnlyList<string> text = ["This answer can no longer be undone here. Nothing is changed."];
        if (placed.Find(key) is { } saved)
        {
            var before = Store.Payments();
            var put = Store.PutBack(saved.AsSaved, saved.Before, saved.Correction);
            if (put == PutBackResult.Done && saved.Lent is { } lent)
                _loans.Restore(lent, UserId);
            text = put switch
            {
                PutBackResult.Done => PutBackText(saved, before),
                PutBackResult.RuleRemoved =>
                    ["Not undone: the rule that placed this payment before is removed. Nothing is changed."],
                _ => ["Not undone: somebody changed this payment after it. Nothing is changed."],
            };
            placed.Remove(key!);
        }

        var undone = notices.Add(new Notice(text));
        return Redirect(PaymentReturn.IsTimeline(Back)
            ? PaymentReturn.To(Back, undone, id)
            : $"{Back}{(Back.Contains('?') ? '&' : '?')}melding={undone}");
    }

    private List<string> PutBackText(PlacedAnswer saved, IReadOnlyList<Payment> before)
    {
        var payments = Store.Payments();
        var now = payments.ToDictionary(payment => payment.Id);
        var named = saved.Correction.Paired.Select(one => one.Id).Append(saved.Before.Id).ToHashSet();
        var differing = saved.Correction.Paired.Where(one => !now[one.Id].Parts.SequenceEqual(one.Before))
            .Select(one => now[one.Id])
            .Concat(PlacedNow.Changed(before, payments).Where(payment => !named.Contains(payment.Id)))
            .ToList();
        var back = now[saved.Before.Id].Parts.SequenceEqual(saved.Before.Parts);
        List<string> text = back
            ? ["Undone: the payment is placed as before."]
            : ["Undone, but the payment is not placed as before, because what placed it is gone.",
                .. Said([now[saved.Before.Id]])];
        if (differing.Count == 0)
            return text;

        const string Differently = "Some of what changed with it is placed differently now.";
        if (back)
            text[0] = $"{text[0]} {Differently}";
        else
            text.Add(Differently);
        text.AddRange(Said(differing));
        return text;
    }

    private IEnumerable<string> Said(IReadOnlyList<Payment> payments) =>
        PlacedNow.Say(payments, Store.Accounts(), _budget.Lines()).Select(said => $"{said}.");

    protected override IReadOnlyList<(long LineId, decimal Amount)> Suggested(
        BankTransaction latest, IReadOnlyList<BudgetLine> chosen)
    {
        var current = _payment.Parts
            .Where(part => part.LineId is not null)
            .Select(part => (LineId: part.LineId!.Value, part.Amount))
            .OrderBy(part => part.LineId)
            .ToList();

        return current.Select(part => part.LineId).ToHashSet().SetEquals(chosen.Select(line => line.Id))
            ? current
            : base.Suggested(latest, chosen);
    }

    private RedirectResult Saved(
        long id, RuleTarget target, Rule? rule, bool replaces, long? previous, Correction correction, string? borrowed,
        LoanSnapshot? lent)
    {
        var asSaved = Store.Payments().Single(payment => payment.Id == id);
        var parts = asSaved.Parts;
        var row = _payment.Transaction;
        var now = parts.Count == 1 ? $": {Words.BelongsPersonFirst(parts[0])}" : $" {parts.Count} lines";
        var text = new List<string>
        {
            $"Saved: {Words.Read(row).Title}, {Dutch.Euro(row.Amount)}, {Dutch.Date(row.Date)}",
            $"It is now on{now}.",
        };

        var then = new List<string>();
        if (borrowed is not null)
            then.Add(borrowed);
        if (SaidOfCard(correction.Paired) is { } said)
            then.Add(said);
        if (rule is not null)
        {
            var (others, contradicted) = PlaceOthers(Question, target);
            then.Add(contradicted ? "Another rule says something else, so this is asked again."
                : replaces ? "This replaces an earlier rule for new payments."
                : "New payments like this go there too.");
            if (others > 0)
                then.Add($"Also placed now: {Count(others)}.");
        }

        var old = _rules.All().FirstOrDefault(known => known.Id == previous);
        NoticeLink? link = null;
        if (old is not null && old.Target != target)
        {
            then.Add("The rule that placed this payment before still exists.");
            link = new NoticeLink("See the rules", $"/transacties/regels#regel-{old.Id}");
        }

        if (then.Count > 2)
        {
            text[1] = $"{text[1]} {then[0]}";
            then.RemoveAt(0);
        }

        if (then.Count > 0)
            text.Add(string.Join(' ', then));

        var change = $"/transacties/anders/{id}?split=true&terug={Uri.EscapeDataString(Back)}";
        var undo = correction.Reversible
            ? $"/transacties/anders/{id}?handler=Undo&key={placed.Add(new PlacedAnswer(_payment, asSaved, correction, lent))}&terug={Uri.EscapeDataString(Back)}"
            : null;
        var key = notices.Add(new Notice(text, link)
        {
            Undo = undo is null ? null : new PostedUndo(undo),
            Split = parts.Count > 1
                ? new SplitShown(parts.Select(part => (Words.BelongsPersonFirst(part), part.Amount)).ToList(), change)
                : null,
        });
        return Redirect(PaymentReturn.To(Back, key, id));
    }

    private IActionResult Stale(long id)
    {
        if (PaymentReturn.IsTimeline(Back))
            return Redirect(PaymentReturn.To(Back, notices.Add(Notice.Refused(
                ["This payment was answered in the meantime, so nothing is saved. You see how it is placed now."])), id));

        Message = Changed;
        ModelState.Clear();
        Active = new Card(Question, Current(), null, [], null);
        return Page();
    }

    private Answer Current()
    {
        var first = _payment.Parts.FirstOrDefault();
        var answer = new Answer
        {
            Lines = _payment.Parts.Where(part => part.LineId is not null).Select(part => part.LineId!.Value).ToList(),
            Account = first?.OtherAccountId,
        };
        if (first?.OtherAccountId is not null)
            answer.Other = [Answer.Transfer];
        if (first?.Reason is { } reason)
            answer.Outside(reason);

        return answer;
    }

    private bool Load(long id, string? terug)
    {
        ReadWords();
        if (Url.IsLocalUrl(terug) && PaymentReturn.Allowed(terug))
            Back = terug;

        if (Store.Payments().SingleOrDefault(payment => payment.Id == id) is not { } payment)
            return false;

        _payment = payment;
        var question = Core.Questions.Group([new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)])[0];
        _ownAccount = Core.Rules.Match(payment.Transaction, Words.Accounts, []) is RuleTarget.Transfer;
        Question = _ownAccount ? question with { Conditions = null } : question;
        return true;
    }

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "This payment does not exist.",
    };
}
