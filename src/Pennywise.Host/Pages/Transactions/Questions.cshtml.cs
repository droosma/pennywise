using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class QuestionsModel(
    OpenQuestions open, TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer,
    OwnAccountGuesses guesses, ProposalStore proposals, OpenProposals proposed, SavedNotices notices, SavedAnswers answers,
    BankNames names)
    : AnswerPageModel(store, budget, rules, users, importer, names)
{
    private readonly RuleStore _rules = rules;

    private const string AlreadyAnswered = "This question is already answered. Nothing is saved.";

    public string? Message { get; private set; }

    public Notice? Notice { get; private set; }

    public SavedAnswer? Saved { get; private set; }

    public string? SavedKey { get; private set; }

    public Question? Before { get; private set; }

    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public int Guessed { get; private set; }

    public int Ready { get; private set; }

    public IReadOnlyDictionary<string, Proposal> Thoughts { get; private set; } = new Dictionary<string, Proposal>();

    private IReadOnlySet<string> _possiblyOwn = new HashSet<string>();

    public override string? OwnAccountNumber(Question question)
    {
        var number = Account.Normalize(question.Latest.Transaction.CounterAccount);
        return _possiblyOwn.Contains(number) ? number : null;
    }

    public Card Fresh(Question question)
    {
        var answer = new Answer();
        if (Thought(question) is { } proposal)
        {
            if (proposal.Kind == ProposalKind.Outside)
                (answer.Kind, answer.Reason) = (Answer.Outside, proposal.Reason);
            else
                answer.Lines = [.. proposal.LineIds];
        }

        return new Card(question, answer, null, [], null);
    }

    public Proposal? Thought(Question question) =>
        Thoughts.TryGetValue(Core.Questions.Key(question), out var proposal) && !proposed.Ready(proposal) ? proposal : null;

    public string Thinks(Proposal proposal)
    {
        var target = proposal.Kind == ProposalKind.Outside
            ? "Outside the budget"
            : string.Join(" and ", proposal.LineIds.Select(Words.Line));
        return $"{proposed.ModelName} thinks: {target} ({proposal.Chance}%)";
    }

    public void OnGet(string? fout, string? melding, string? bij, string? split)
    {
        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Show();

        if (answers.Find(melding) is { } saved)
        {
            (Saved, SavedKey) = (saved, melding);
            Before = Questions.FirstOrDefault(question => saved.Following.Contains(Core.Questions.Key(question)));
        }
        else if (notices.Find(melding) is { } notice)
        {
            Notice = notice;
            Before = Questions.FirstOrDefault(question => Core.Questions.Key(question) == bij);
        }

        if (split is not null)
            ShowSplit(split);
    }

    public IActionResult OnPost(string? ids, Answer answer)
    {
        Show();
        var asked = (ids ?? "").Split(',').Select(id => long.TryParse(id, out var number) ? number : 0).ToHashSet();
        var payments = open.Payments().Where(payment => asked.Contains(payment.Id)).ToList();
        if (payments.Count == 0 || payments.Count != asked.Count
            || Core.Questions.Group(payments) is not [var question])
        {
            Message = AlreadyAnswered;
            return Page();
        }

        if (Save(question, answer) is { } done)
            return done;

        return Refused();
    }

    public IActionResult OnPostSplit(string? key, Answer answer)
    {
        Show();
        if (Unchanged(key) is not var (saved, question))
            return Page();

        if (Read(question, answer) is not var (_, placements))
        {
            Active = Active! with { Change = key };
            return Refused();
        }

        if (!Store.PlaceAgain(Answered(saved), placements, UserId))
        {
            Message = ChangedMeanwhile;
            return Page();
        }

        var now = Store.Payments().ToDictionary(payment => payment.Id);
        answers.Change(key!, saved with
        {
            AsSaved = saved.AsSaved
                .Select(payment => saved.Answered.Contains(payment.Id) ? now[payment.Id] : payment)
                .ToList(),
        });
        return ToSaved(key!);
    }

    public IActionResult OnPostUndo(string? key)
    {
        if (answers.Find(key) is not { } saved)
            return ToNotice("This answer can no longer be undone here. Nothing is changed.");

        var ruled = saved.Rule is { } made && _rules.All().Any(rule => rule.Id == made.Id);
        if (Store.Undo(saved.AsSaved, saved.Rule) is not { } undoneCount)
            return ToNotice(
                "Not undone: somebody changed a payment of this answer after it. Nothing is changed.");

        answers.Remove(key!);
        var text = new List<string>
        {
            undoneCount == 1
                ? "Undone: 1 payment is a question again."
                : $"Undone: {undoneCount} payments are questions again.",
        };
        if (ruled)
            text.Add(saved.Rule!.Replaced.Count > 0 ? "The earlier rule is back." : "The rule of this answer is gone.");

        return ToNotice(string.Join(' ', text), saved.Question);
    }

    private const string ChangedMeanwhile =
        "Somebody changed a payment of this answer after it. Nothing is changed.";

    private RedirectResult? Save(Question question, Answer answer)
    {
        if (Read(question, answer) is not var (target, placements))
            return null;

        var following = Questions.Select(Core.Questions.Key)
            .SkipWhile(key => key != Core.Questions.Key(question))
            .Skip(1)
            .ToList();
        var (rule, replaces) = NewRule(question, target, answer.Always);
        if (Store.Answer(placements, rule, UserId) is not { } answered)
        {
            Message = AlreadyAnswered;
            return null;
        }

        proposals.Forget(Core.Questions.Key(question));
        var done = rule is null ? [] : Followed(question, target, replaces);
        var ids = placements.Select(placement => placement.Id).ToList();
        var made = answered.Rule?.Id;
        var asSaved = Store.Payments()
            .Where(payment => ids.Contains(payment.Id)
                || (made is not null && payment.Parts.Any(part => part.RuleId == made)))
            .ToList();
        return ToSaved(answers.Add(
            new SavedAnswer(Core.Questions.Key(question), ids, asSaved, answered.Rule, done, following)));
    }

    private void ShowSplit(string key)
    {
        if (Unchanged(key) is not var (saved, question))
            return;

        var parts = saved.Latest.Parts.Where(part => part.LineId is not null).OrderBy(part => part.LineId).ToList();
        if (parts.Count < 2)
            return;

        var answer = new Answer
        {
            Kind = Answer.OnLines,
            Lines = parts.Select(part => part.LineId!.Value).ToList(),
            Parts = parts.ToDictionary(part => part.LineId!.Value, part => (string?)BudgetForms.Input(Math.Abs(part.Amount))),
        };
        Active = new Card(question, answer, null, answer.Lines, null) { Change = key };
    }

    private (SavedAnswer Saved, Question Question)? Unchanged(string? key)
    {
        if (answers.Find(key) is not { } saved)
        {
            Message = "This answer can no longer be changed here. Nothing is changed.";
            return null;
        }

        var now = Store.Payments().ToDictionary(payment => payment.Id);
        if (Answered(saved).Any(payment => !now[payment.Id].Parts.SequenceEqual(payment.Parts)))
        {
            Message = ChangedMeanwhile;
            return null;
        }

        var question = Core.Questions.Group(Answered(saved)
            .Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)))[0];
        return (saved, question);
    }

    private static List<Payment> Answered(SavedAnswer saved) =>
        saved.AsSaved.Where(payment => saved.Answered.Contains(payment.Id)).ToList();

    private PageResult Refused()
    {
        var shown = Active?.Question.Payments.Select(payment => payment.Id).ToHashSet() ?? [];
        Questions = Core.Questions.Group(open.Payments().Where(payment => !shown.Contains(payment.Id)));
        ReadThoughts();
        return Page();
    }

    private RedirectResult ToSaved(string key) => Redirect($"/transacties/vragen?melding={key}#saved");

    private RedirectResult ToNotice(string text, string? question = null) => Redirect(
        $"/transacties/vragen?melding={notices.Add(new Notice([text]))}&bij={Uri.EscapeDataString(question ?? "")}#saved");

    private void Show()
    {
        ReadWords();
        ReadOwn();
        Questions = Core.Questions.Group(open.Payments());
        ReadThoughts();
    }

    private void ReadThoughts()
    {
        Thoughts = proposed.For(Questions);
        Ready = Thoughts.Values.Count(proposed.Ready);
    }

    private void ReadOwn()
    {
        var found = guesses.Read();
        Guessed = found.Guesses.Count;
        _possiblyOwn = found.Candidates();
    }
}
