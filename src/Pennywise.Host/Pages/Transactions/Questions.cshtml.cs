using Microsoft.AspNetCore.Mvc;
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

[ExpiredForm]
public sealed class QuestionsModel(
    OpenQuestions open, TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer) : PageModel
{
    private const string AlreadyAnswered = "Deze vraag is al beantwoord. Er is niets opgeslagen.";

    public string? Message { get; private set; }

    public IReadOnlyList<string> Done { get; private set; } = [];

    public Card? Active { get; private set; }

    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public IReadOnlyList<BudgetLine> Lines { get; private set; } = [];

    public IReadOnlyList<Account> Accounts { get; private set; } = [];

    private IReadOnlyList<(string Value, string Label)> Owners { get; set; } = [];

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "De pagina was verlopen. Er is niets opgeslagen. Probeer het opnieuw.";
        Read();
    }

    public void OnPost(string? ids, Answer answer)
    {
        Read();
        var asked = (ids ?? "").Split(',').Select(id => long.TryParse(id, out var number) ? number : 0).ToHashSet();
        var payments = open.Payments().Where(payment => asked.Contains(payment.Id)).ToList();
        if (payments.Count == 0 || payments.Count != asked.Count
            || Core.Questions.Group(payments) is not [var question])
        {
            Message = AlreadyAnswered;
            return;
        }

        Save(question, answer);
        var shown = Active?.Question.Payments.Select(payment => payment.Id).ToHashSet() ?? [];
        Questions = Core.Questions.Group(open.Payments().Where(payment => !shown.Contains(payment.Id)));
    }

    public IReadOnlyList<BudgetLine> Choices(Question question) =>
        Lines.Where(line => !(question.Latest.Transaction.Date >= line.StoppedFrom))
            .OrderBy(line => line.Owner != BudgetView.Joint)
            .ThenBy(line => line.Owner)
            .ThenBy(line => line.Group)
            .ThenBy(line => line.Name)
            .ThenBy(line => line.Part)
            .ToList();

    public IReadOnlyList<Account> Others(Question question) =>
        Accounts.Where(account => question.Payments.All(payment => payment.AccountId != account.Id)).ToList();

    public string Label(long lineId)
    {
        var line = Lines.Single(line => line.Id == lineId);
        var name = line.Part is null ? line.Name : $"{line.Name} ({line.Part})";
        var owner = line.Owner == BudgetView.Joint ? "" : $" · {AccountForm.Label(Owners, line.Owner)}";
        return $"{line.Group} · {name}{owner}";
    }

    public string RuleSentence(Question question, RuleTarget? target)
    {
        var rule = question.Conditions!;
        var sentence = rule.MoneyIn == true ? "Voortaan: geld dat je ontvangt" : "Voortaan: geld dat je betaalt";
        var conditions = new List<string>();
        if (rule.CounterAccount is { } counter)
            conditions.Add($"{(rule.MoneyIn == true ? "van" : "aan")} rekening {counter}");
        if (rule.CreditorId is { } creditor)
            conditions.Add($"met incassant-ID {creditor}");
        if (rule.Mandate is { } mandate)
            conditions.Add($"met machtiging {mandate}");
        if (rule.TextContains is { } text)
            conditions.Add($"met ‘{text}’ in de naam of omschrijving");

        var goes = target switch
        {
            RuleTarget.Lines { Ids.Count: 1 } one => $"gaat naar {Label(one.Ids[0])}",
            RuleTarget.Lines many =>
                $"wordt verdeeld over {Listed(many.Ids.Select(Label).ToList())}, naar de gebudgetteerde bedragen",
            RuleTarget.Transfer transfer =>
                $"telt als overboeking tussen eigen rekeningen ({Accounts.Single(account => account.Id == transfer.AccountId).Name})",
            RuleTarget.Outside outside => $"valt buiten het budget ({outside.Reason})",
            _ => "gaat naar wat je hier kiest. Bij meer posten verdeelt Pennywise naar de gebudgetteerde bedragen",
        };

        return $"{sentence} {string.Join(", ", conditions)}, {goes}.";
    }

    private void Save(Question question, Answer answer)
    {
        RuleTarget target;
        List<(long, Placement)> placements;
        switch (answer.Kind)
        {
            case Answer.OnLines:
                var chosen = Choices(question).Where(line => answer.Lines.Contains(line.Id)).ToList();
                if (chosen.Count == 0 || chosen.Count != answer.Lines.Distinct().Count())
                {
                    Ask(question, answer, "Kies minstens één post.");
                    return;
                }

                target = new RuleTarget.Lines(chosen.Select(line => line.Id).ToList());
                if (Divide(question, answer, chosen, target) is not { } divided)
                    return;
                placements = divided;
                break;
            case Answer.Transfer:
                if (Others(question).All(account => account.Id != answer.Account))
                {
                    Ask(question, answer, "Kies de eigen rekening van deze overboeking.");
                    return;
                }

                target = new RuleTarget.Transfer(answer.Account!.Value);
                placements = Same(question, new Placement.Transfer(answer.Account.Value));
                break;
            case Answer.Outside:
                if (string.IsNullOrWhiteSpace(answer.Reason))
                {
                    Ask(question, answer, "Vul een reden in waarom dit buiten het budget valt.");
                    return;
                }

                target = new RuleTarget.Outside(answer.Reason.Trim());
                placements = Same(question, new Placement.Outside(answer.Reason.Trim()));
                break;
            default:
                Ask(question, answer, "Kies wat voor betaling dit is.");
                return;
        }

        Store(question, target, placements, answer.Always);
    }

    private List<(long, Placement)>? Divide(Question question, Answer answer, List<BudgetLine> chosen, RuleTarget target)
    {
        if (chosen.Count == 1)
            return Same(question, payment => new Placement.OnLines([(chosen[0].Id, payment.Amount)]));

        var latest = question.Latest.Transaction;
        var suggested = Split.ByBudget(latest.Amount, chosen, latest.Date);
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

        var unchanged = parts.Select(part => part.Amount).SequenceEqual(suggested.Select(part => Math.Abs(part.Amount)));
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

    private void Ask(Question question, Answer answer, string problem) =>
        Active = new Card(question, answer, problem, [], null);

    private void Store(Question question, RuleTarget target, List<(long, Placement)> placements, bool always)
    {
        var rule = always && question.Conditions is { } conditions ? conditions with { Target = target } : null;
        var replaces = rule is not null && rules.All().Any(old => Core.Rules.SameConditions(old, rule) && old.Target != target);
        if (!store.Answer(placements, rule, CurrentUser.From(User)!.Id))
        {
            Message = AlreadyAnswered;
            return;
        }

        var done = new List<string> { $"Opgeslagen: {Count(placements.Count)} geplaatst." };
        if (rule is not null)
        {
            done.Add(RuleSentence(question, target));
            if (replaces)
                done.Add("Dit vervangt een eerdere regel voor dezelfde betalingen.");

            var others = importer.PlaceUnplaced().Count;
            if (others > 0)
                done.Add($"Meteen ook geplaatst uit andere open vragen: {Count(others)}.");

            var known = rules.All();
            if (question.Payments.Any(payment => Core.Rules.Match(payment.Transaction, Accounts, known) != target))
                done.Add("Let op: een andere regel zegt iets anders. Pennywise vraagt dit de volgende keer weer.");
        }

        Done = done;
    }

    private static string Listed(List<string> names) => $"{string.Join(", ", names[..^1])} en {names[^1]}";

    private static string Count(int payments) => payments == 1 ? "1 betaling" : $"{payments} betalingen";

    private void Read()
    {
        Lines = budget.Lines();
        Accounts = store.Accounts();
        Owners = AccountForm.Owners(users);
        Questions = Core.Questions.Group(open.Payments());
    }
}
