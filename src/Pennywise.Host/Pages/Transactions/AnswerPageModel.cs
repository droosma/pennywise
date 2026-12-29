using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class Answer
{
    public const string OnLines = "lines";
    public const string Transfer = "transfer";
    public const string Outside = "outside";

    public string? Kind { get; set; } = OnLines;

    public List<long> Lines { get; set; } = [];

    public Dictionary<long, string?> Parts { get; set; } = [];

    public long? Account { get; set; }

    public string? Reason { get; set; }

    public bool Always { get; set; }
}

public sealed record Card(Question Question, Answer Answer, string? Problem, IReadOnlyList<long> Split, RuleTarget? Target);

public abstract class AnswerPageModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer) : PageModel
{
    public Card? Active { get; protected set; }

    public PlacementWords Words { get; private set; } = null!;

    public virtual string? Seen => null;

    public virtual string NoRule => "Deze betaling heeft niets om een regel op te maken. Pennywise vraagt het de volgende keer weer.";

    protected TransactionStore Store => store;

    protected string UserId => CurrentUser.From(User)!.Id;

    protected void ReadWords() =>
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users));

    public IReadOnlyList<BudgetLine> Choices(Question question) =>
        Words.Lines.Where(line => !(question.Latest.Transaction.Date >= line.StoppedFrom)).ToList();

    public IReadOnlyList<Account> Others(Question question) =>
        Words.Accounts.Where(account => question.Payments.All(payment => payment.AccountId != account.Id)).ToList();

    public string RuleSentence(Question question, RuleTarget? target) =>
        $"Voortaan: {PlacementWords.Conditions(question.Conditions!)}, {Words.Goes(target)}.";

    protected virtual IReadOnlyList<(long LineId, decimal Amount)> Suggested(
        BankTransaction latest, IReadOnlyList<BudgetLine> chosen) => Split.ByBudget(latest.Amount, chosen, latest.Date);

    protected (RuleTarget Target, List<(long Id, Placement Placement)> Placements)? Read(Question question, Answer answer)
    {
        switch (answer.Kind)
        {
            case Answer.OnLines:
                var chosen = Choices(question).Where(line => answer.Lines.Contains(line.Id)).ToList();
                if (chosen.Count == 0 || chosen.Count != answer.Lines.Distinct().Count())
                    return Ask(question, answer, "Kies minstens één post.");

                var lines = new RuleTarget.Lines(chosen.Select(line => line.Id).ToList());
                return Divide(question, answer, chosen, lines) is { } divided ? (lines, divided) : null;
            case Answer.Transfer:
                if (Others(question).All(account => account.Id != answer.Account))
                    return Ask(question, answer, "Kies de eigen rekening van deze overboeking.");

                return (new RuleTarget.Transfer(answer.Account!.Value),
                    Same(question, new Placement.Transfer(answer.Account.Value)));
            case Answer.Outside:
                if (string.IsNullOrWhiteSpace(answer.Reason))
                    return Ask(question, answer, "Vul een reden in waarom dit buiten het budget valt.");

                return (new RuleTarget.Outside(answer.Reason.Trim()),
                    Same(question, new Placement.Outside(answer.Reason.Trim())));
            default:
                return Ask(question, answer, "Kies wat voor betaling dit is.");
        }
    }

    protected (Rule? Rule, bool Replaces) NewRule(Question question, RuleTarget target, bool always)
    {
        var rule = always && question.Conditions is { } conditions ? conditions with { Target = target } : null;
        var replaces = rule is not null && rules.All().Any(old => Core.Rules.SameConditions(old, rule) && old.Target != target);
        return (rule, replaces);
    }

    protected IReadOnlyList<string> Followed(Question question, RuleTarget target, bool replaces)
    {
        var done = new List<string> { RuleSentence(question, target) };
        if (replaces)
            done.Add("Dit vervangt een eerdere regel voor dezelfde betalingen.");

        var others = importer.PlaceUnplaced().Count;
        if (others > 0)
            done.Add($"Meteen ook geplaatst uit andere open vragen: {Count(others)}.");

        var known = rules.All();
        if (question.Payments.Any(payment => Core.Rules.Match(payment.Transaction, Words.Accounts, known) != target))
            done.Add("Let op: een andere regel zegt iets anders. Pennywise vraagt dit de volgende keer weer.");

        return done;
    }

    public static string Count(int payments) => payments == 1 ? "1 betaling" : $"{payments} betalingen";

    private List<(long, Placement)>? Divide(Question question, Answer answer, List<BudgetLine> chosen, RuleTarget target)
    {
        if (chosen.Count == 1)
            return Same(question, payment => new Placement.OnLines([(chosen[0].Id, payment.Amount)]));

        var latest = question.Latest.Transaction;
        var suggested = Suggested(latest, chosen);
        var ids = suggested.Select(part => part.LineId).ToList();
        if (!answer.Parts.Keys.ToHashSet().SetEquals(ids))
        {
            answer.Parts = suggested.ToDictionary(part => part.LineId, part => (string?)BudgetForms.Input(Math.Abs(part.Amount)));
            Active = new Card(question, answer, null, ids, target);
            return null;
        }

        var typed = ids.Select(id => (LineId: id, Amount: ReadPart(answer.Parts[id]))).ToList();
        if (typed.Any(part => part.Amount is null))
        {
            Active = new Card(question, answer, "Vul bij elke post een bedrag in, zoals 1.234,56.", ids, target);
            return null;
        }

        var parts = typed.Select(part => (part.LineId, Amount: part.Amount!.Value)).ToList();
        var total = parts.Sum(part => part.Amount);
        var due = Math.Abs(latest.Amount);
        if (total != due)
        {
            Active = new Card(question, answer,
                $"De delen zijn samen {Dutch.Euro(total)}, maar de betaling is {Dutch.Euro(due)}. " +
                $"Het verschil is {Dutch.Euro(Math.Abs(due - total))} {(total < due ? "te weinig" : "te veel")}. " +
                "Er is niets opgeslagen.",
                ids, target);
            return null;
        }

        var budgeted = Split.ByBudget(latest.Amount, chosen, latest.Date).Select(part => Math.Abs(part.Amount));
        var unchanged = parts.Select(part => part.Amount).SequenceEqual(budgeted);
        return Same(question, payment => new Placement.OnLines(
            unchanged || due == 0m
                ? Split.ByBudget(payment.Amount, chosen, payment.Date)
                : Split.InProportion(payment.Amount, parts)));
    }

    private static decimal? ReadPart(string? text) =>
        Dutch.TryAmount(text ?? "", out var amount) && amount >= 0m ? amount : null;

    private static List<(long, Placement)> Same(Question question, Placement placement) =>
        question.Payments.Select(payment => (payment.Id, placement)).ToList();

    private static List<(long, Placement)> Same(Question question, Func<BankTransaction, Placement> placement) =>
        question.Payments.Select(payment => (payment.Id, placement(payment.Transaction))).ToList();

    private (RuleTarget, List<(long, Placement)>)? Ask(Question question, Answer answer, string problem)
    {
        Active = new Card(question, answer, problem, [], null);
        return null;
    }
}
