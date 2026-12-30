using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class QuestionsModel(
    OpenQuestions open, TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer,
    OwnAccountGuesses guesses, ProposalStore proposals,
    OpenProposals proposed)
    : AnswerPageModel(store, budget, rules, users, importer)
{
    private const string AlreadyAnswered = "This question is already answered. Nothing is saved.";

    public string? Message { get; private set; }

    public IReadOnlyList<string> Done { get; private set; } = [];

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

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Show();
    }

    public void OnPost(string? ids, Answer answer)
    {
        Show();
        var asked = (ids ?? "").Split(',').Select(id => long.TryParse(id, out var number) ? number : 0).ToHashSet();
        var payments = open.Payments().Where(payment => asked.Contains(payment.Id)).ToList();
        if (payments.Count == 0 || payments.Count != asked.Count
            || Core.Questions.Group(payments) is not [var question])
        {
            Message = AlreadyAnswered;
            return;
        }

        Save(question, answer);
        ReadOwn();
        var shown = Active?.Question.Payments.Select(payment => payment.Id).ToHashSet() ?? [];
        Questions = Core.Questions.Group(open.Payments().Where(payment => !shown.Contains(payment.Id)));
        ReadThoughts();
    }

    private void Save(Question question, Answer answer)
    {
        if (Read(question, answer) is not var (target, placements))
            return;

        var (rule, replaces) = NewRule(question, target, answer.Always);
        if (!Store.Answer(placements, rule, UserId))
        {
            Message = AlreadyAnswered;
            return;
        }

        proposals.Forget(Core.Questions.Key(question));
        var done = new List<string> { $"Saved: {Count(placements.Count)} placed." };
        if (rule is not null)
            done.AddRange(Followed(question, target, replaces));

        Done = done;
    }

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
