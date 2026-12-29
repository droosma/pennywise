using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class QuestionsModel(
    OpenQuestions open, TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer)
    : AnswerPageModel(store, budget, rules, users, importer)
{
    private const string AlreadyAnswered = "Deze vraag is al beantwoord. Er is niets opgeslagen.";

    public string? Message { get; private set; }

    public IReadOnlyList<string> Done { get; private set; } = [];

    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "De pagina was verlopen. Er is niets opgeslagen. Probeer het opnieuw.";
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
        var shown = Active?.Question.Payments.Select(payment => payment.Id).ToHashSet() ?? [];
        Questions = Core.Questions.Group(open.Payments().Where(payment => !shown.Contains(payment.Id)));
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

        var done = new List<string> { $"Opgeslagen: {Count(placements.Count)} geplaatst." };
        if (rule is not null)
            done.AddRange(Followed(question, target, replaces));

        Done = done;
    }

    private void Show()
    {
        ReadWords();
        Questions = Core.Questions.Group(open.Payments());
    }
}
