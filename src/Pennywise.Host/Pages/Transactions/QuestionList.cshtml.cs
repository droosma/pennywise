using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record QuestionRow(Question Question, string Title, string Value, IReadOnlyList<string> Fits)
{
    public long Id => Question.Latest.Id;
}

public sealed record BarLine(LineChoice Choice, string Key, string? Person, int? Used);

public sealed record AccountChip(long Id, string Name, int Questions);

[ExpiredForm]
[RequestFormLimits(ValueCountLimit = 20_000)]
public sealed class QuestionListModel(
    OpenQuestions open, TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer,
    BankNames names, OpenProposals proposed, ProposalStore proposals, OwnAccountGuesses guesses, TogetherProposals together,
    SavedBatches batches, SavedNotices notices, AnswerUndo undo) : PageModel
{
    public const string Outside = "outside";
    private const string Here = "/transacties/vragen/lijst";

    public IReadOnlyList<QuestionRow> Rows { get; private set; } = [];

    public IReadOnlyList<Difference> Differences { get; private set; } = [];

    public IReadOnlyList<AccountChip> Chips { get; private set; } = [];

    public IReadOnlyList<BarLine> Lines { get; private set; } = [];

    public int All { get; private set; }

    public Naming Naming { get; private set; } = Naming.None;

    public string? Search { get; private set; }

    public long? Account { get; private set; }

    public IReadOnlySet<string> Ticked { get; private set; } = new HashSet<string>();

    public string? Message { get; private set; }

    public string? Chosen { get; private set; }

    public bool Always { get; private set; } = true;

    public bool Every { get; private set; }

    public Notice? Notice { get; private set; }

    public SavedBatch? Saved { get; private set; }

    public string? SavedKey { get; private set; }

    public int Guessed { get; private set; }

    public int Together { get; private set; }

    public int Ready { get; private set; }

    public void OnGet(string? zoek, long? rekening, string? melding, string? fout)
    {
        (Search, Account) = (zoek, rekening);
        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        if (batches.Find(melding) is { } saved)
            (Saved, SavedKey) = (saved, melding);
        else
            Notice = notices.Find(melding);

        Show();
    }

    public IActionResult OnPost(string? zoek, long? rekening, string? line, bool always, bool every)
    {
        (Search, Account, Chosen, Always, Every) = (zoek, rekening, line, always, every);
        var chosen = Request.Form["Chosen"].OfType<string>().ToList();
        Show();
        Ticked = chosen.ToHashSet();
        if (chosen.Count == 0)
            return Refuse("Tick at least one question. Nothing is saved.");
        if (string.IsNullOrEmpty(line))
            return Refuse("Choose a budget line. Nothing is saved.");

        var groups = Core.Questions.Group(open.Payments())
            .ToDictionary(question => Ids(question.Payments.Select(payment => payment.Id)));
        var questions = chosen.Distinct().Select(value => groups.GetValueOrDefault(Ids(Parse(value)))).ToList();
        if (questions.Any(question => question is null))
            return Refuse(Gone(chosen.Where(value => !groups.ContainsKey(Ids(Parse(value))))));

        var lines = budget.Lines();
        var lineIds = line == Outside ? [] : Parse(line);
        var answers = new List<ManyAnswer>();
        foreach (var question in questions.OfType<Question>())
        {
            if (line == Outside)
                answers.Add(ManyAnswers.Outside(question));
            else if (ManyAnswers.OnLines(question, lineIds, lines) is { } answer)
                answers.Add(answer);
            else
                return Refuse(
                    $"This budget line cannot take {Naming.Of(question.Latest.Transaction).Title}: " +
                    "it had stopped on the date of the payment. Nothing is saved.");
        }

        var shown = Rows;
        var withRules = ManyAnswers.WithRules(answers, always, every);
        if (store.Answer(withRules, CurrentUser.From(User)!.Id) is not { } answered)
            return Refuse("A chosen question was already answered in another window. Nothing is saved.");

        var choice = line == Outside
            ? null
            : ManyAnswers.Lines(lines, answers.Max(answer => answer.Question.Latest.Transaction.Date))
                .FirstOrDefault(choice => lineIds.Any(choice.LineIds.Contains));
        var ruled = withRules.Select(one => one.Rule).OfType<Rule>().ToList();
        var key = Keep(answers, ruled, answered, choice);

        var first = shown.TakeWhile(row => !chosen.Contains(row.Value)).Count();
        var left = store.Unplaced().Select(payment => payment.Id).ToHashSet();
        var next = first == 0
            ? null
            : shown.Skip(first).FirstOrDefault(row => left.Contains(row.Id))
                ?? shown.Take(first).LastOrDefault(row => left.Contains(row.Id));
        return Redirect($"{Link(Search, Account, key)}{(next is null ? "" : $"#r{next.Id}")}");
    }

    public IActionResult OnPostUndo(string? key, string? zoek, long? rekening)
    {
        var text = batches.Find(key) is { } saved
            ? undo.Undo(key!, saved).Text
            : ["This answer can no longer be undone here. Nothing is changed."];
        return Redirect(Link(zoek, rekening, notices.Add(new Notice(text))));
    }

    public string Link(string? search, long? account, string? message = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(search))
            query.Add($"zoek={Uri.EscapeDataString(search)}");
        if (account is { } id)
            query.Add($"rekening={id}");
        if (message is not null)
            query.Add($"melding={message}");
        return query.Count == 0 ? Here : $"{Here}?{string.Join('&', query)}";
    }

    public string OwnerLabel(string owner) => AccountForm.Label(AccountForm.Owners(users), owner);

    private string Keep(
        IReadOnlyList<ManyAnswer> answers, IReadOnlyList<Rule> ruled, IReadOnlyList<Answered> answered, LineChoice? choice)
    {
        foreach (var answer in answers)
            proposals.Forget(Core.Questions.Key(answer.Question));

        var ids = answers.SelectMany(answer => answer.Placements).Select(placement => placement.TransactionId).ToList();
        var made = answered.Select(one => one.Rule).OfType<MadeRule>().ToList();
        var ruleIds = made.Select(rule => rule.Id).ToHashSet();
        var done = new List<string>();
        if (made.Count > 0)
        {
            importer.PlaceUnplaced();
            done.Add(made.Count == 1 ? "1 rule from now on." : $"{made.Count} rules from now on.");
        }

        var own = store.Accounts();
        var known = rules.All();
        var answeredIds = ids.ToHashSet();
        var asSaved = store.Payments()
            .Where(payment => answeredIds.Contains(payment.Id)
                || payment.Parts.Any(part => part.RuleId is { } rule && ruleIds.Contains(rule)))
            .ToList();
        if (asSaved.Count > ids.Count)
            done.Add($"Also placed by these rules: {AnswerPageModel.Count(asSaved.Count - ids.Count)}.");
        var covered = answers.Where(answer => answer.Question.Conditions is { } conditions
            && ruled.Any(rule => Core.Rules.SameConditions(rule, conditions)));
        if (made.Count > 0 && covered.Any(answer => answer.Question.Payments.Any(payment =>
            Core.Rules.Match(payment.Transaction, own, known) != answer.Target)))
        {
            done.Add("Another rule says something else: Pennywise asks this again next time.");
        }

        return batches.Add(new SavedBatch(ids, asSaved, made, answers.Count, choice, done));
    }

    private PageResult Refuse(string message)
    {
        Message = message;
        return Page();
    }

    private string Gone(IEnumerable<string> values)
    {
        var ids = values.SelectMany(Parse).ToHashSet();
        var left = store.Unplaced().Select(payment => payment.Id).ToHashSet();
        var lost = store.Payments().Where(payment => ids.Contains(payment.Id)).ToList();
        var answered = lost.Where(payment => !left.Contains(payment.Id)).ToList();
        var named = string.Join(", ", (answered.Count > 0 ? answered : lost)
            .Select(payment => Naming.Of(payment.Transaction).Title).Distinct());
        if (named.Length == 0)
            named = "A chosen question";

        return answered.Count > 0
            ? $"{named}: already answered in another window. Nothing is saved."
            : $"{named}: changed since this page was opened. Nothing is saved.";
    }

    private void Show()
    {
        Naming = names.Read();
        var payments = store.Payments();
        var questions = open.Questions();
        Differences = Bills.Differences(payments);
        Guessed = guesses.Read().Guesses.Count;
        Together = together.Read().Count;
        Ready = open.Ready();
        All = questions.Count;
        var accounts = store.Accounts();
        Chips = accounts
            .Select(account => new AccountChip(account.Id, account.Name,
                questions.Count(question => question.Payments.Any(payment => payment.AccountId == account.Id))))
            .Where(chip => chip.Questions > 0 || chip.Id == Account)
            .ToList();

        var shown = questions
            .Where(question => Account is null || question.Payments.Any(payment => payment.AccountId == Account))
            .Where(question => ManyAnswers.Finds(Search, Texts(question)))
            .ToList();
        var lines = budget.Lines();
        var date = shown.Count == 0 ? DateOnly.MinValue : shown.Min(question => question.Latest.Transaction.Date);
        var choices = ManyAnswers.Lines(lines, date);
        var used = store.LastUsedLines()
            .Select(id => choices.FirstOrDefault(choice => choice.LineIds.Contains(id)))
            .OfType<LineChoice>()
            .Distinct()
            .ToList();
        var owners = AccountForm.Owners(users);
        Lines = choices
            .OrderBy(choice => choice.Owner != BudgetView.Joint)
            .ThenBy(choice => choice.Owner)
            .ThenBy(choice => choice.Group)
            .ThenBy(choice => choice.Name)
            .Select(choice => new BarLine(choice, Ids(choice.LineIds),
                choice.Owner == BudgetView.Joint ? null : AccountForm.Label(owners, choice.Owner),
                used.IndexOf(choice) is var rank and >= 0 ? rank : null))
            .ToList();

        var earlier = Core.Questions.Examples(payments, Naming);
        var thoughts = proposed.For(shown);
        Rows = shown.Select(question => new QuestionRow(
            question,
            Naming.Of(question.Latest.Transaction).Title,
            string.Join(',', question.Payments.Select(payment => payment.Id)),
            Core.Fits.For(question, lines, earlier, thoughts.GetValueOrDefault(Core.Questions.Key(question)), Naming, accounts)
                .Select(fit => choices.FirstOrDefault(choice => fit.LineIds.All(choice.LineIds.Contains)))
                .OfType<LineChoice>()
                .Select(choice => Ids(choice.LineIds))
                .Distinct()
                .ToList())).ToList();
    }

    private IEnumerable<string> Texts(Question question) =>
        question.Payments
            .SelectMany(payment => new[]
            {
                payment.Transaction.CounterName, payment.Transaction.Description, Dutch.Euro(Math.Abs(payment.Transaction.Amount)),
            })
            .Append(Naming.Of(question.Latest.Transaction).Title)
            .Append(Dutch.Euro(Math.Abs(question.Total)));

    private static List<long> Parse(string value) => value
        .Split(',')
        .Select(id => long.TryParse(id, out var number) ? number : 0)
        .ToList();

    private static string Ids(IEnumerable<long> ids) => string.Join(',', ids.Order());
}
