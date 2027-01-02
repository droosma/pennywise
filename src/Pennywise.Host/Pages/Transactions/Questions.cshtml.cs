using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record BillQuestion(Difference Difference, string Title, string Ask);

[ExpiredForm]
public sealed class QuestionsModel(
    OpenQuestions open, TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer,
    OwnAccountGuesses guesses, ProposalStore proposals, OpenProposals proposed, SavedNotices notices, SavedAnswers answers,
    SettlementStore settlements, TogetherProposals together, BankNames names, DepositReader deposits,
    TogetherVisits visits, AnswerUndo undo, LoanStore loans)
    : AnswerPageModel(store, budget, rules, users, importer, names, deposits, loans)
{
    private readonly TransactionStore _store = store;
    private readonly RuleStore _rules = rules;
    private readonly Users _users = users;

    private readonly LoanStore _loans = loans;
    private readonly DepositReader _deposits = deposits;

    private const string AlreadyAnswered = "This question is already answered. Nothing is saved.";

    public string? Message { get; private set; }

    public Notice? Notice { get; private set; }

    public SavedAnswer? Saved { get; private set; }

    public string? SavedKey { get; private set; }

    private List<long> _later = [];

    private const string Proposals = "/transacties/voorstellen?bezoek=";

    private string? _back;

    private const string ToDo = "/transacties?toon=te-doen";

    private string? _list;

    public override string? ListAt => _list;

    public string Carried => _list is null ? "" : $"&lijst={Uri.EscapeDataString(_list)}";

    public string ListLink => $"{_list ?? ToDo}{(Active is null ? "" : $"#g{RowOf(Active.Question.Latest.Id)}")}";

    public override string? ReturnTo => _back;

    public override string? Later => _later.Count == 0 ? null : string.Join(',', _later);

    public override string SaveLabel => "Save and next";

    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public IReadOnlyList<Difference> Differences { get; private set; } = [];

    public BillQuestion? Higher { get; private set; }

    public IReadOnlyList<HeldPayments> Held { get; private set; } = [];

    public int Guessed { get; private set; }

    public int Ready { get; private set; }

    public int Together { get; private set; }

    public Together? Pair { get; private set; }

    public TogetherWords PairWords => new(Words.Accounts, Words.Naming);

    public string PairVisit { get; private set; } = "";

    private Proposed _together = null!;

    public IReadOnlyDictionary<string, Proposal> Thoughts { get; private set; } = new Dictionary<string, Proposal>();

    private IReadOnlySet<string> _possiblyOwn = new HashSet<string>();

    public override string? OwnAccountNumber(Question question)
    {
        var number = Account.Normalize(question.Latest.Transaction.CounterAccount);
        return _possiblyOwn.Contains(number) ? number : null;
    }

    public override Proposal? Thought(Question question) =>
        PairOf(question) is null
        && Thoughts.TryGetValue(Core.Questions.Key(question), out var proposal) && !proposed.Ready(proposal)
            ? proposal
            : null;

    public override string Why(Fit fit) => fit.Why == Fits.Guess ? $"the guess of {proposed.ModelName}" : fit.Why;

    public string? SkipLink => _back is not null || Active is null || Active.Change is not null || Questions.Count < 2
        ? null
        : $"/transacties/vragen?later={string.Join(',', _later.Where(id => !Holds(Active.Question, id)).Append(Active.Question.Latest.Id))}{Carried}";

    public string Thinks(Proposal proposal)
    {
        var target = proposal.Kind == ProposalKind.Outside
            ? "Outside the budget"
            : string.Join(" and ", proposal.LineIds.Select(Words.Line));
        return $"{proposed.ModelName} thinks: {target} ({proposal.Chance}%)";
    }

    public IActionResult OnGet(
        string? fout, string? melding, string? bij, string? split, long? vraag, string? later, string? terug, string? lijst)
    {
        ReadBack(terug);
        ReadList(lijst);
        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        ReadLater(later);
        Show();

        if (answers.Find(melding) is { } saved)
            (Saved, SavedKey) = (saved, melding);
        else if (notices.Find(melding) is { } notice)
            Notice = notice;

        if (split is not null)
        {
            ShowSplit(split);
            if (Active is not null)
                return Page();
        }

        var direct = vraag is { } id ? Direct(id) : null;
        if (_back is not null && direct is null)
            return Redirect(Notice is not null && vraag is { } divided ? $"{_back}&melding={melding}&verdeeld={divided}" : _back);

        var asked = direct
            ?? Questions.FirstOrDefault(question => Notice is not null && Core.Questions.Key(question) == bij)
            ?? Next();
        if (asked is not null)
        {
            Active = Fresh(asked);
            Pair = PairOf(asked);
            if (Pair is not null)
                PairVisit = visits.Add(TogetherVisit.Of(_together, open.Unplaced().Select(payment => payment.Id).ToHashSet()));
        }

        return Page();
    }

    private void ReadBack(string? terug) =>
        _back = Url.IsLocalUrl(terug) && terug.StartsWith(Proposals, StringComparison.Ordinal) ? terug : null;

    private void ReadList(string? lijst) => _list =
        Url.IsLocalUrl(lijst) && lijst.StartsWith("/transacties?", StringComparison.Ordinal) ? lijst : null;

    private Question? Direct(long id)
    {
        if (Questions.FirstOrDefault(question => Holds(question, id)) is { } listed)
            return listed;

        if (Core.Questions.Group(open.Payments()).FirstOrDefault(question => Holds(question, id)) is { } proposedOne)
            return proposedOne;

        return open.All().FirstOrDefault(question => Holds(question, id));
    }

    private long RowOf(long id) => open.All().FirstOrDefault(question => Holds(question, id))?.Latest.Id ?? id;

    public bool MovedBetweenAccounts(Question question) =>
        _together.Moved.Any(moved => Holds(question, moved.Payment.Id));

    private Together? PairOf(Question question) => _together.ToSettle.FirstOrDefault(together =>
        TogetherWords.Payments(together).Any(payment => Holds(question, payment.Id)));

    private Card Fresh(Question question)
    {
        var answer = new Answer { Always = ByItself(question) };
        if (Thought(question) is { Kind: ProposalKind.Outside } proposal)
            answer.Outside(proposal.Reason);

        return new Card(question, answer, null, [], null);
    }

    private static bool Holds(Question question, long id) => question.Payments.Any(payment => payment.Id == id);

    private Question? Next()
    {
        var first = InList();
        return Questions
            .OrderBy(question => _later.Any(id => Holds(question, id)))
            .ThenBy(question => !question.Payments.Any(payment => first(payment.AccountId)))
            .ThenBy(question => _later.FindLastIndex(id => Holds(question, id)))
            .FirstOrDefault();
    }

    private Func<long, bool> InList()
    {
        var asked = QueryHelpers.ParseQuery(_list?[_list.IndexOf('?')..]);
        string? owner = asked.TryGetValue("wie", out var person) ? person.ToString() : null;
        long? only = long.TryParse(asked.GetValueOrDefault("rekening").ToString(), out var number) ? number : null;
        if (owner is null && only is null)
            return _ => true;

        var accounts = _store.Accounts()
            .Where(account => (owner is null || account.Owner == owner) && (only is null || account.Id == only))
            .Select(account => account.Id)
            .ToHashSet();
        return accounts.Contains;
    }

    private void ReadLater(string? later) => _later = (later ?? "")
        .Split(',')
        .Select(id => long.TryParse(id, out var number) ? number : 0)
        .Where(number => number > 0)
        .ToList();

    public IActionResult OnPost(string? ids, Answer answer, string? later, string? terug, string? lijst)
    {
        ReadBack(terug);
        ReadList(lijst);
        ReadLater(later);
        Show();
        var asked = (ids ?? "").Split(',').Select(id => long.TryParse(id, out var number) ? number : 0).ToHashSet();
        var payments = open.Unplaced().Where(payment => asked.Contains(payment.Id)).ToList();
        if (payments.Count == 0 || payments.Count != asked.Count
            || Core.Questions.Group(payments) is not [var question])
        {
            if (_back is not null)
                return Redirect(_back);

            Message = AlreadyAnswered;
            return ShowNext();
        }

        if (AsksForMoreLines(question, answer))
            return Page();

        var said = answer.Other.Any(IsDeposit)
            ? Deposit(question, answer)
            : Belongs(question, answer) ? Settle(question, answer) : Save(question, answer);
        if (said is { } done)
            return done;

        return Active is null ? ShowNext() : Page();
    }

    public IActionResult OnPostSplit(string? key, Answer answer, string? later, string? lijst)
    {
        ReadList(lijst);
        ReadLater(later);
        Show();
        if (Unchanged(key) is not var (saved, question))
            return ShowNext();

        if (Read(question, answer) is not var (_, placements))
        {
            Active = Active! with { Change = key };
            return Page();
        }

        if (!Store.PlaceAgain(Answered(saved), placements, UserId))
        {
            Message = ChangedMeanwhile;
            return ShowNext();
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

    public IActionResult OnPostUndo(string? key, string? later, string? lijst)
    {
        ReadList(lijst);
        ReadLater(later);
        if (answers.Find(key) is not { } saved)
            return ToNotice(Notice.Refused(["This answer can no longer be undone here. Nothing is changed."]));

        var (done, text) = undo.Undo(key!, saved);
        if (done && saved.Lent is { } lent)
            _loans.Restore(lent, UserId);

        return done ? ToNotice(new Notice(text), saved.Question) : ToNotice(Notice.Refused([.. text]));
    }

    private const string ChangedMeanwhile =
        "Somebody changed a payment of this answer after it. Nothing is changed.";

    private RedirectResult? Save(Question question, Answer answer)
    {
        if (Read(question, answer) is not var (target, placements))
            return null;

        var (rule, replaces) = NewRule(question, target, answer.Always);
        if (Store.Answer(placements, rule, UserId) is not { } answered)
        {
            Message = AlreadyAnswered;
            return null;
        }

        proposals.Forget(Core.Questions.Key(question));
        var ids = placements.Select(placement => placement.Id).ToList();
        var said = SaidOfCard(answered.Paired);
        List<string> done = rule is null ? [] : [.. Followed(question, target, replaces)];
        if (said is not null)
            done.Add(said);
        var before = _loans.Book().LoanOf(question.Latest.Id) is { } known ? _loans.Snapshot(known) : null;
        LoanSnapshot? lent = null;
        if (ApplyLoan(question, answer, target) is { } borrowed)
        {
            done.Add(borrowed);
            lent = before ?? (_loans.Book().LoanOf(question.Latest.Id) is { } after
                ? new LoanSnapshot(after, null, [])
                : null);
        }

        var made = answered.Rule?.Id;
        var asSaved = Store.Payments()
            .Where(payment => ids.Contains(payment.Id)
                || (made is not null && payment.Parts.Any(part => part.RuleId == made)))
            .ToList();
        return ToSaved(answers.Add(
            new SavedAnswer(Core.Questions.Key(question), ids, asSaved, answered.Rule, done)
            {
                Paired = answered.Paired,
                Lent = lent,
            }));
    }

    private static bool IsDeposit(string? other) => other?.StartsWith(Answer.Deposit, StringComparison.Ordinal) == true;

    private bool CanBeDeposit(Question question)
    {
        var own = Store.Accounts();
        var numbers = own.Where(account => !DepositFind.OfPerson(account))
            .Select(account => Account.Normalize(account.Number)).ToHashSet();
        return question.Payments.All(payment => payment.Transaction.Amount > 0
                && own.Any(account => account.Id == payment.AccountId && account.Kind == AccountKind.Joint))
            && !numbers.Contains(Account.Normalize(question.Latest.Transaction.CounterAccount));
    }

    public override DepositOffer? DepositFor(Question question)
    {
        if (!CanBeDeposit(question) || _deposits.Persons() is not { Count: > 0 } persons)
            return null;

        var declined = settlements.Declined();
        var found = _deposits.Find(question.Payments
            .Select(payment => payment.Id)
            .Where(id => !declined.Contains(PersonDeposits.Declined(id))));
        var payers = _deposits.Payers();
        var fits = question.Payments
            .SelectMany(payment => payers(payment.Transaction))
            .Distinct()
            .Where(persons.Contains)
            .ToList();
        return new DepositOffer(fits,
            found.Count < question.Payments.Count ? "from somebody of the household"
                : found.All(deposit => deposit.NearShare) ? "the same as the share"
                : found.Any(deposit => deposit.OwnCost) ? "fits own costs in joint bills"
                : "the same every month", persons);
    }

    private RedirectResult? Deposit(Question question, Answer answer)
    {
        if (answer.Other.Distinct().Count() > 1 || answer.Lines.Count > 0 || answer.Whole.Count > 0
            || answer.Account is not null || !string.IsNullOrWhiteSpace(answer.Reason))
        {
            Ask(question, answer, Field.Kind,
                "You filled in more than one kind of payment. Choose which one it is.",
                "Choose one kind of payment to save this");
            return null;
        }

        var person = answer.Other.First(IsDeposit)[Answer.Deposit.Length..];
        if (!CanBeDeposit(question) || !_deposits.Persons().Contains(person))
        {
            Ask(question, answer, Field.Kind,
                "This cannot be a deposit. A deposit is money of one person that comes in on the joint account.",
                "Choose something else to save this");
            return null;
        }

        var household = Household;
        var placements = question.Payments
            .Select(payment => (payment.Id, (Placement)new Placement.Deposit(person,
                DepositMatch.MonthOf(payment.Transaction.Date, payment.Transaction.Description, household))))
            .ToList();
        var amounts = question.Payments.Select(payment => payment.Transaction.Amount).ToList();
        var rule = answer.Always && question.Conditions is { } conditions
            ? conditions with
            {
                Target = new RuleTarget.Deposit(person),
                Amounts = new AmountRange(Math.Floor(amounts.Min() * 90) / 100, Math.Ceiling(amounts.Max() * 110) / 100),
            }
            : null;
        var replaces = rule is not null
            && _rules.All().Any(old => Core.Rules.SameConditions(old, rule) && old.Target != rule.Target);
        if (Store.Answer(placements, rule, UserId) is not { } answered)
        {
            Message = AlreadyAnswered;
            return null;
        }

        var number = Account.Normalize(question.Latest.Transaction.CounterAccount);
        var earlier = Store.PersonAccounts().FirstOrDefault(account => account.Number == number)?.Person;
        PersonAccount? learned = null;
        if (number.Length > 0 && !Store.PersonAccounts().Contains(new PersonAccount(number, person))
            && Store.Accounts().All(account => Account.Normalize(account.Number) != number))
        {
            Store.KeepPersonAccount(number, person, UserId);
            learned = new PersonAccount(number, person);
        }

        proposals.Forget(Core.Questions.Key(question));
        var done = rule is null ? [] : Followed(question with { Conditions = rule }, rule.Target, replaces);
        var ids = placements.Select(placement => placement.Id).ToList();
        var made = answered.Rule?.Id;
        var asSaved = Store.Payments()
            .Where(payment => ids.Contains(payment.Id)
                || (made is not null && payment.Parts.Any(part => part.RuleId == made)))
            .ToList();
        return ToSaved(answers.Add(new SavedAnswer(Core.Questions.Key(question), ids, asSaved, answered.Rule, done)
        {
            Learned = learned,
            Earlier = earlier,
        }));
    }

    public override Offer? OfferFor(Question question)
    {
        var persons = _users.Persons();
        if (question.Latest.Transaction.Amount < 0)
            return new Offer(persons, []);

        var payments = Store.Payments();
        var paid = payments.ToDictionary(payment => payment.Id);
        var advances = settlements.Open()
            .Select(advance => new BackChoice($"a{advance.Id}",
                $"{advance.For}: {Words.Read(paid[advance.PaymentId].Transaction).Title}, {Dutch.Date(advance.Date)}, " +
                $"{Dutch.Euro(advance.Amount - advance.Back)} still to come back",
                paid[advance.PaymentId].Transaction));
        var near = Near(question, payments)
            .Select(payment => new BackChoice($"p{payment.Id}",
                $"{Words.Read(payment.Transaction).Title}, {Dutch.Date(payment.Transaction.Date)}, " +
                $"{Dutch.Euro(-payment.Transaction.Amount)}",
                payment.Transaction));
        return new Offer(persons, advances.Concat(near).ToList());
    }

    private static IReadOnlyList<StoredTransaction> Near(Question question, IReadOnlyList<Payment> payments) =>
        Settlements.PaidNear(
            Incoming(question),
            payments.Where(payment => payment.Parts.Count == 0)
                .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))
                .ToList()).Take(5).ToList();

    private static List<StoredTransaction> Incoming(Question question) =>
        question.Payments.Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction)).ToList();

    private static bool Belongs(Question question, Answer answer) =>
        question.Latest.Transaction.Amount < 0
            ? answer.Other.Contains(Answer.PaidFor)
            : answer.Other.Contains(Answer.PaidBack) && !string.IsNullOrEmpty(answer.Back);

    private RedirectResult? Settle(Question question, Answer answer)
    {
        if (answer.Other.Distinct().Count() > 1 || answer.Lines.Count > 0 || answer.Whole.Count > 0
            || answer.Account is not null || !string.IsNullOrWhiteSpace(answer.Reason))
        {
            Ask(question, answer, Field.Kind,
                "You filled in more than one kind of payment. Choose which one it is.",
                "Choose one kind of payment to save this");
            return null;
        }

        try
        {
            return question.Latest.Transaction.Amount < 0 ? PaidFor(question, answer) : PaidBack(question, answer);
        }
        catch (InvalidOperationException refused)
        {
            Ask(question, answer, question.Latest.Transaction.Amount < 0 ? Field.Person : Field.Back,
                refused.Message, "Choose something else to save this");
            return null;
        }
    }

    private RedirectResult? PaidFor(Question question, Answer answer)
    {
        var person = string.IsNullOrWhiteSpace(answer.PersonName) ? answer.Person?.Trim() : answer.PersonName.Trim();
        if (string.IsNullOrEmpty(person))
        {
            Ask(question, answer, Field.Person, "Choose or type who this was for.", "Say who it was for to save this");
            return null;
        }

        var ids = question.Payments.Select(payment => payment.Id).ToList();
        settlements.PaidFor(ids, person, UserId);
        return Settled(question, answer, ids, ids,
            $"Still to come back from {person}: {Dutch.Euro(Math.Abs(question.Total))}.");
    }

    private RedirectResult? PaidBack(Question question, Answer answer)
    {
        var payments = Store.Payments();
        var incoming = Incoming(question);
        var ids = incoming.Select(payment => payment.Id).ToList();
        var chosen = answer.Back![1..];
        if (answer.Back[0] == 'a'
            && settlements.Open().FirstOrDefault(advance => $"{advance.Id}" == chosen) is { } open)
        {
            var paid = payments.Single(payment => payment.Id == open.PaymentId);
            settlements.Settle(
                [new Together(new StoredTransaction(paid.Id, paid.AccountId, paid.Transaction), incoming,
                    PaidWith.PaidBack, null, 0, open.For)], UserId);
            return Settled(question, answer, ids, ids,
                $"Paid back by {open.For}: {Words.Read(paid.Transaction).Title}.");
        }

        if (answer.Back[0] == 'p' && Near(question, payments).FirstOrDefault(payment => $"{payment.Id}" == chosen) is { } near)
        {
            settlements.Settle(
                [new Together(near, incoming, PaidWith.PaidBack, null,
                    -(near.Transaction.Amount + question.Total))], UserId);
            return Settled(question, answer, ids, [.. ids, near.Id],
                $"Also settled: {Words.Read(near.Transaction).Title}, {Dutch.Euro(near.Transaction.Amount)}.");
        }

        Ask(question, answer, Field.Back, "That is not open any more. Choose again.", "Choose what is paid back to save this");
        return null;
    }

    private RedirectResult Settled(
        Question question, Answer answer, List<long> answered, List<long> changed, string done)
    {
        List<string> lines = answer.Always ? [done, "No rule is made for this kind of answer."] : [done];
        proposals.Forget(Core.Questions.Key(question));
        var asSaved = Store.Payments().Where(payment => changed.Contains(payment.Id)).ToList();
        return ToSaved(answers.Add(new SavedAnswer(Core.Questions.Key(question), answered, asSaved, null, lines)));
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

    private PageResult ShowNext()
    {
        Show();
        Active = Next() is { } question ? Fresh(question) : null;
        return Page();
    }

    private string Keep => $"{(Later is { } later ? $"&later={later}" : "")}{Carried}";

    private RedirectResult ToSaved(string key) => Redirect(_back is null
        ? $"/transacties/vragen?melding={key}{Keep}#saved"
        : $"{_back}&melding={key}#q{answers.Find(key)!.Question}");

    private RedirectResult ToNotice(Notice notice, string? question = null) => Redirect(
        $"/transacties/vragen?melding={notices.Add(notice)}&bij={Uri.EscapeDataString(question ?? "")}{Keep}#saved");

    private void Show()
    {
        ReadWords();
        ReadOwn();
        Questions = open.Questions();
        Held = open.Held();
        _together = together.Read();
        Together = _together.Count;
        ReadDifferences();
        ReadThoughts();
    }

    private void ReadDifferences()
    {
        var payments = Store.Payments();
        Differences = Bills.Differences(payments);
        Higher = null;
        if (Differences.Count == 0)
            return;

        var first = Differences[0];
        var amount = Dutch.Euro(Math.Abs(first.Amount));
        var standing = Bills.PartyKey(first.Payment.Transaction) is { } party
            && _rules.SaidOnce(first.Payment.Id) is null
            && Bills.For(party, first.Payment.Transaction.Date, _rules.Bills()) is not null;
        var date = Dutch.Date(first.Payment.Transaction.Date);
        var ask = standing && Bills.Changed(first.Payment, payments, first.Amount)
            ? $"This bill is {amount} {(first.Amount > 0 ? "higher" : "lower")} since {Dutch.Date(Bills.Since(first.Payment, payments))}. Which part is it?"
            : first.Amount > 0
                ? $"{amount} of this bill of {date} is not divided yet. Which part is it?"
                : $"The parts of this bill of {date} are {amount} too much. Which part is it?";
        Higher = new BillQuestion(first, Words.Read(first.Payment.Transaction).Title, ask);
    }

    private void ReadThoughts()
    {
        Thoughts = proposed.For(Core.Questions.Group(open.Payments()));
        Ready = Thoughts.Values.Count(proposed.Ready);
    }

    private void ReadOwn()
    {
        var found = guesses.Read();
        Guessed = found.Guesses.Count;
        _possiblyOwn = found.Candidates();
    }
}
