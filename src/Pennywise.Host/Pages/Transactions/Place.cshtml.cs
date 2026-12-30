using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class PlaceModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer, SavedNotices notices)
    : AnswerPageModel(store, budget, rules, users, importer)
{
    private const string Changed =
        "This payment was placed differently in the meantime. Nothing is saved. Below is how it is placed now.";

    private readonly RuleStore _rules = rules;

    private Payment _payment = null!;

    private bool _ownAccount;

    public Question Question { get; private set; } = null!;

    public string? Message { get; private set; }

    public string Back { get; private set; } = "/transacties";

    public Payment Payment => _payment;

    public override string? Seen => string.Join(';', _payment.Parts);

    public override string NoRule => _ownAccount
        ? "Pennywise recognises the own account and sees such payments as a transfer. A rule does not change that."
        : base.NoRule;

    public IActionResult OnGet(long id, string? terug, string? fout)
    {
        if (!Load(id, terug))
            return Missing();

        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Active = new Card(Question, Current(), null, [], null);
        return Page();
    }

    public IActionResult OnPost(long id, string? terug, string? seen, Answer answer)
    {
        if (!Load(id, terug))
            return Missing();

        if ((seen ?? "") != Seen)
            return Stale();

        if (Read(Question, answer) is not var (target, placements))
            return Page();

        var (rule, replaces) = NewRule(Question, target, answer.Always);
        var previous = _payment.Parts.Select(part => part.RuleId).FirstOrDefault(ruleId => ruleId is not null);
        if (!Store.Correct(_payment, placements[0].Placement, rule, UserId))
        {
            Load(id, terug);
            return Stale();
        }

        return Saved(id, target, rule, replaces, previous);
    }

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

    private RedirectResult Saved(long id, RuleTarget target, Rule? rule, bool replaces, long? previous)
    {
        var parts = Store.Payments().Single(payment => payment.Id == id).Parts;
        var row = _payment.Transaction;
        var text = new List<string>
        {
            $"Saved: the payment of {Dutch.Date(row.Date)} ({PlacementWords.Who(row)}, {Dutch.Euro(row.Amount)}) " +
            $"is now on: {string.Join(", ", parts.Select(Words.Belongs))}.",
        };

        if (rule is not null)
        {
            text.AddRange(Followed(Question, target, replaces));
            text.Add("Other payments that were already placed stay where they are.");
        }

        var old = _rules.All().FirstOrDefault(known => known.Id == previous);
        NoticeLink? link = null;
        if (old is not null && old.Target != target)
        {
            text.Add($"The rule that placed this payment before still exists: {PlacementWords.Conditions(old)}, " +
                $"{Words.Goes(old.Target)}.");
            link = new NoticeLink("See the rules", $"/transacties/regels#regel-{old.Id}");
        }

        var key = notices.Add(new Notice(text, link));
        return Redirect($"{Back}{(Back.Contains('?') ? '&' : '?')}melding={key}");
    }

    private PageResult Stale()
    {
        Message = Changed;
        ModelState.Clear();
        Active = new Card(Question, Current(), null, [], null);
        return Page();
    }

    private Answer Current()
    {
        var first = _payment.Parts.FirstOrDefault();
        return new Answer
        {
            Kind = first?.OtherAccountId is not null ? Answer.Transfer
                : first?.Reason is not null ? Answer.Outside
                : Answer.OnLines,
            Lines = _payment.Parts.Where(part => part.LineId is not null).Select(part => part.LineId!.Value).ToList(),
            Account = first?.OtherAccountId,
            Reason = first?.Reason,
        };
    }

    private bool Load(long id, string? terug)
    {
        ReadWords();
        if (Url.IsLocalUrl(terug) && terug.StartsWith("/transacties", StringComparison.Ordinal))
            Back = terug;

        if (Store.Payments().SingleOrDefault(payment => payment.Id == id) is not { } payment)
            return false;

        _payment = payment;
        var question = Core.Questions.Group([new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)])[0];
        var counter = Account.Normalize(payment.Transaction.CounterAccount);
        _ownAccount = Words.Accounts.Any(account => account.Id != payment.AccountId && Account.Normalize(account.Number) == counter);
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
