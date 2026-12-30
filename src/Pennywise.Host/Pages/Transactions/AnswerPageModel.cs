using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class Answer
{
    public const string OnLines = "lines";
    public const string Transfer = "transfer";
    public const string Outside = "outside";

    public string? Kind { get; set; }

    public string? Was { get; set; }

    public List<long> Lines { get; set; } = [];

    public Dictionary<long, string?> Parts { get; set; } = [];

    public long? Account { get; set; }

    public string? Reason { get; set; }

    public bool Always { get; set; }
}

public enum Field
{
    Kind,
    Lines,
    Account,
    Reason,
    Split,
}

public sealed record Problem(Field Field, string Message, string Todo);

public sealed record Card(Question Question, Answer Answer, Problem? Problem, IReadOnlyList<long> Split, RuleTarget? Target)
{
    public string? Change { get; init; }

    public bool Unsaved => Problem is not null;

    public string Button => Split.Count > 0 ? "Save this split" : "Save";

    public string? Wrong(Field field) => Problem?.Field == field ? Problem.Message : null;
}

public abstract class AnswerPageModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer, BankNames names)
    : PageModel
{
    public Card? Active { get; protected set; }

    public PlacementWords Words { get; private set; } = null!;

    public virtual string? Seen => null;

    public virtual string? ReturnTo => null;

    public virtual string NoRule => "This payment has nothing to make a rule from. Pennywise asks again next time.";

    public virtual string? OwnAccountNumber(Question question) => null;

    protected TransactionStore Store => store;

    protected string UserId => CurrentUser.From(User)!.Id;

    protected void ReadWords() =>
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());

    public IReadOnlyList<BudgetLine> Choices(Question question) =>
        Words.Lines.Where(line => !(question.Latest.Transaction.Date >= line.StoppedFrom)).ToList();

    public IReadOnlyList<Account> Others(Question question) =>
        Words.Accounts.Where(account => question.Payments.All(payment => payment.AccountId != account.Id)).ToList();

    public string RuleSentence(Question question, RuleTarget? target) =>
        $"From now on: {Words.Conditions(question.Conditions!, question.Latest.Transaction)}, {Words.Goes(target)}.";

    protected virtual IReadOnlyList<(long LineId, decimal Amount)> Suggested(
        BankTransaction latest, IReadOnlyList<BudgetLine> chosen) => Split.ByBudget(latest.Amount, chosen, latest.Date);

    protected (RuleTarget Target, List<(long Id, Placement Placement)> Placements)? Read(Question question, Answer answer)
    {
        if (answer.Kind is null || answer.Kind == answer.Was)
        {
            var filled = Filled(answer);
            if (filled.Count == 1)
            {
                answer.Kind = filled[0].Kind;
            }
            else if (filled.Count > 1)
            {
                answer.Kind = answer.Was = null;
                return Ask(question, answer, Field.Kind,
                    $"You filled in {string.Join(" and ", filled.Select(kind => kind.Name))}. Choose which one it is.",
                    "Choose one kind of payment to save this");
            }
        }

        switch (answer.Kind)
        {
            case Answer.OnLines:
                var chosen = Choices(question).Where(line => answer.Lines.Contains(line.Id)).ToList();
                if (chosen.Count == 0 || chosen.Count != answer.Lines.Distinct().Count())
                    return Ask(question, answer, Field.Lines,
                        "Choose at least one budget line.", "Choose a budget line to save this");

                var lines = new RuleTarget.Lines(chosen.Select(line => line.Id).ToList());
                return Divide(question, answer, chosen, lines) is { } divided ? (lines, divided) : null;
            case Answer.Transfer:
                if (Others(question).All(account => account.Id != answer.Account))
                    return Ask(question, answer, Field.Account,
                        "Choose the own account of this transfer.", "Choose an own account to save this");

                return (new RuleTarget.Transfer(answer.Account!.Value),
                    Same(question, new Placement.Transfer(answer.Account.Value)));
            case Answer.Outside:
                if (string.IsNullOrWhiteSpace(answer.Reason))
                    return Ask(question, answer, Field.Reason,
                        "Enter a reason why this is outside the budget.", "Enter a reason to save this");

                return (new RuleTarget.Outside(answer.Reason.Trim()),
                    Same(question, new Placement.Outside(answer.Reason.Trim())));
            default:
                return Ask(question, answer, Field.Kind,
                    "Choose what kind of payment this is.", "Choose a kind of payment to save this");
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
            done.Add("This replaces an earlier rule for the same payments.");

        var (others, contradicted) = PlaceOthers(question, target);
        if (others > 0)
            done.Add($"Also placed at once from other open questions: {Count(others)}.");
        if (contradicted)
            done.Add("Note: another rule says something else. Pennywise asks this again next time.");

        return done;
    }

    protected (int Placed, bool Contradicted) PlaceOthers(Question question, RuleTarget target)
    {
        var placed = importer.PlaceUnplaced().Count;
        var known = rules.All();
        return (placed, question.Payments.Any(payment => Core.Rules.Match(payment.Transaction, Words.Accounts, known) != target));
    }

    public static string Count(int payments) => payments == 1 ? "1 payment" : $"{payments} payments";

    private List<(long, Placement)>? Divide(Question question, Answer answer, List<BudgetLine> chosen, RuleTarget target)
    {
        if (chosen.Count == 1)
            return Same(question, payment => new Placement.OnLines([(chosen[0].Id, payment.Amount)]));

        var latest = question.Latest.Transaction;
        var suggested = Suggested(latest, chosen);
        var ids = suggested.Select(part => part.LineId).ToList();
        var parts = suggested.Select(part => (part.LineId, Amount: Math.Abs(part.Amount))).ToList();
        if (answer.Parts.Count > 0)
        {
            var typed = ids.Select(id => (LineId: id, Amount: ReadPart(answer.Parts.GetValueOrDefault(id)))).ToList();
            if (typed.Any(part => part.Amount is null) || answer.Parts.Count != ids.Count)
                return Refuse("Enter an amount for each budget line, such as 1.234,56.",
                    "Enter an amount for each line to save this");

            parts = typed.Select(part => (part.LineId, Amount: part.Amount!.Value)).ToList();
        }

        var total = parts.Sum(part => part.Amount);
        var due = Math.Abs(latest.Amount);
        if (total != due)
            return Refuse(
                $"The parts add up to {Dutch.Euro(total)}, but the payment is {Dutch.Euro(due)}. " +
                $"The difference is {Dutch.Euro(Math.Abs(due - total))} {(total < due ? "too little" : "too much")}. " +
                "Nothing is saved.",
                "Make the parts add up to save this");

        var budgeted = Split.ByBudget(latest.Amount, chosen, latest.Date)
            .ToDictionary(part => part.LineId, part => Math.Abs(part.Amount));
        var unchanged = parts.All(part => budgeted[part.LineId] == part.Amount);
        return Same(question, payment => new Placement.OnLines(
            unchanged || due == 0m
                ? Split.ByBudget(payment.Amount, chosen, payment.Date)
                : Split.InProportion(payment.Amount, parts)));

        List<(long, Placement)>? Refuse(string message, string todo)
        {
            Active = new Card(question, answer, new Problem(Field.Split, message, todo), ids, target);
            return null;
        }
    }

    private static List<(string Kind, string Name)> Filled(Answer answer)
    {
        var filled = new List<(string, string)>();
        if (answer.Lines.Count > 0)
            filled.Add((Answer.OnLines, "budget lines"));
        if (answer.Account is not null)
            filled.Add((Answer.Transfer, "an own account"));
        if (!string.IsNullOrWhiteSpace(answer.Reason))
            filled.Add((Answer.Outside, "a reason"));

        return filled;
    }

    private static decimal? ReadPart(string? text) =>
        Dutch.TryAmount(text ?? "", out var amount) && amount >= 0m ? amount : null;

    private static List<(long, Placement)> Same(Question question, Placement placement) =>
        question.Payments.Select(payment => (payment.Id, placement)).ToList();

    private static List<(long, Placement)> Same(Question question, Func<BankTransaction, Placement> placement) =>
        question.Payments.Select(payment => (payment.Id, placement(payment.Transaction))).ToList();

    private (RuleTarget, List<(long, Placement)>)? Ask(
        Question question, Answer answer, Field field, string message, string todo)
    {
        Active = new Card(question, answer, new Problem(field, message, todo), [], null);
        return null;
    }
}
