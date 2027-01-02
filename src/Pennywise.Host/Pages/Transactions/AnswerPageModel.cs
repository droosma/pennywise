using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class Answer
{
    public const string Transfer = "transfer";
    public const string Else = "else";
    public const string PaidFor = "for";
    public const string PaidBack = "Paid back to us";
    public const string Deposit = "deposit:";
    public const string RepaidFrom = "repaid:";

    public static readonly IReadOnlyList<string> Reasons = ["Holiday or day out", "One-time purchase", PaidBack];

    public List<long> Lines { get; set; } = [];

    public List<long> Current { get; set; } = [];

    public List<string> Whole { get; set; } = [];

    public List<string> Other { get; set; } = [];

    public Dictionary<long, string?> Parts { get; set; } = [];

    public long? Account { get; set; }

    public string? Reason { get; set; }

    public bool Always { get; set; }

    public string? Person { get; set; }

    public string? PersonName { get; set; }

    public string? Back { get; set; }

    public string? Pick { get; set; }

    public bool More { get; set; }

    public bool AskedLoan { get; set; }

    public bool Borrowed { get; set; }

    public long? ComesBack { get; set; }

    public void Press()
    {
        if (string.IsNullOrEmpty(Pick))
        {
            if (Lines.Count == 0 && Whole.Count == 0 && Other.Count == 0 && Account is null && string.IsNullOrWhiteSpace(Reason))
                Lines = [.. Current];
            return;
        }

        (Whole, Parts, Account, Reason, Person, PersonName, Back) = ([], [], null, null, null, null, null);
        const string reason = "other:";
        if (Pick.StartsWith(RepaidFrom, StringComparison.Ordinal) && long.TryParse(Pick[RepaidFrom.Length..], out var from))
            (Lines, Other, Account) = ([], [Transfer], from);
        else if (Pick.StartsWith(reason, StringComparison.Ordinal))
            (Lines, Other) = ([], [Pick[reason.Length..]]);
        else
            (Lines, Other) = (LineChooserField.Ids(Pick), []);
    }

    public void Outside(string reason)
    {
        if (Reasons.Contains(reason))
            Other = [reason];
        else
            (Other, Reason) = ([Else], reason);
    }
}

public enum Field
{
    Kind,
    Lines,
    Account,
    Reason,
    Split,
    Person,
    Back,
}

public sealed record Problem(Field Field, string Message, string Todo);

public sealed record Card(Question Question, Answer Answer, Problem? Problem, IReadOnlyList<long> Split, RuleTarget? Target)
{
    public string? Change { get; init; }

    public bool Multi { get; init; }

    public bool Unsaved => Problem is not null;

    public string? Wrong(Field field) => Problem?.Field == field ? Problem.Message : null;
}

public sealed record BackChoice(string Value, string Text, BankTransaction Payment);

public sealed record Offer(IReadOnlyList<string> Persons, IReadOnlyList<BackChoice> Back);

public sealed record BorrowOffer(string Lender, IReadOnlyList<Account> From, bool Ticked, long? Chosen);

public sealed record DepositOffer(IReadOnlyList<string> Fits, string Why, IReadOnlyList<string> Persons);

public abstract class AnswerPageModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer, BankNames names,
    DepositReader payers, LoanStore loans)
    : PageModel
{
    protected HouseholdMonths Household => budget.Calendar();

    public Card? Active { get; protected set; }

    public PlacementWords Words { get; private set; } = null!;

    public virtual string? Seen => null;

    public virtual string? ReturnTo => null;

    public virtual string? Later => null;

    public virtual string? ListAt => null;

    public virtual string SaveLabel => "Save";

    public virtual Proposal? Thought(Question question) => null;

    public virtual Offer? OfferFor(Question question) => null;

    public virtual DepositOffer? DepositFor(Question question) => null;

    public virtual string Why(Fit fit) => fit.Why;

    protected virtual bool ProposesLoan => true;

    public BorrowOffer? BorrowFor(Card card)
    {
        var question = card.Question;
        if (Lender(question) is not { } lender)
            return null;

        var from = Words.Accounts
            .Where(account => account.Id != lender.Id && account.Kind != AccountKind.CreditCard)
            .ToList();
        if (from.Count == 0)
            return null;

        var answer = card.Answer;
        var latest = question.Latest.Transaction;
        var book = loans.Book();
        var loan = book.Loans.FirstOrDefault(loan => loan.Id == book.LoanOf(question.Latest.Id));
        var lines = answer.Lines.Count > 0 ? answer.Lines : FitsFor(question).FirstOrDefault()?.LineIds.ToList() ?? [];
        var own = store.Purposes()
            .Where(purpose => purpose.AccountId != lender.Id && purpose.LineIds.Any(lines.Contains))
            .Select(purpose => (long?)purpose.AccountId)
            .FirstOrDefault(id => from.Any(account => account.Id == id));
        var ticked = answer.AskedLoan ? answer.Borrowed
            : loan is not null && !ProposesLoan
                || (ProposesLoan && (Loans.HasAdvanceWord(latest) || (lender.Kind == AccountKind.Bills && own is not null)));
        var chosen = answer.AskedLoan ? answer.ComesBack
            : loan is not null ? loan.ComesBackFrom
            : own ?? from.FirstOrDefault(account => account.Kind == AccountKind.Joint)?.Id;
        return new BorrowOffer(lender.Name, from, ticked, chosen);
    }

    protected string? ApplyLoan(Question question, Answer answer, RuleTarget target)
    {
        if (!answer.AskedLoan || Lender(question) is not { } lender)
            return null;

        var id = question.Latest.Id;
        var known = loans.Book().LoanOf(id);
        if (!answer.Borrowed || target is RuleTarget.Transfer)
        {
            if (known is not { } loan)
                return null;

            loans.Unborrow(loan);
            return "It is no longer borrowed money.";
        }

        var from = Words.Accounts.FirstOrDefault(account =>
            account.Id == answer.ComesBack && account.Id != lender.Id && account.Kind != AccountKind.CreditCard);
        loans.Borrow(id, lender.Id, from?.Id, UserId);
        return from is null
            ? $"Borrowed from {lender.Name}."
            : $"Borrowed from {lender.Name}, comes back from {from.Name}.";
    }

    private Account? Lender(Question question) =>
        question.Payments.Count == 1 && question.Latest.Transaction.Amount < 0
            ? Words.Accounts.FirstOrDefault(account =>
                account.Id == question.Latest.AccountId && Loans.CanBorrowFrom(account))
            : null;

    public IReadOnlyList<LineChoice> LineChoices(Question question) =>
        Fits.Choices(Words.Lines, question.Latest.Transaction.Date);

    public const int MostFits = 3;

    public LineChooserModel Chooser(Card card)
    {
        var question = card.Question;
        var latest = question.Latest.Transaction;
        var answer = card.Answer;
        var tabs = LineChooser.Tabs(Words.Lines, latest.Date);
        var fromJoint = Words.Accounts.Any(account =>
            account.Id == question.Latest.AccountId && account.Kind is AccountKind.Joint or AccountKind.Bills);
        var multi = SeveralLines(card);
        var said = answer.Other.Count > 0 || answer.Account is not null || !string.IsNullOrWhiteSpace(answer.Reason)
            || card.Problem?.Field is Field.Account or Field.Reason or Field.Person or Field.Back;
        var chosen = Words.Lines.FirstOrDefault(line => answer.Lines.Contains(line.Id))?.Owner;
        var earlier = FitsFor(question).Where(fit => fit.Why == Fits.LastTime).SelectMany(fit => fit.LineIds).ToList();
        var open = chosen ?? (said
            ? LineChooserModel.NotInBudget
            : LineChooser.FirstTab(payers.WhoPaid(question.Latest.AccountId, latest), earlier, tabs, Words.Lines));

        return new LineChooserModel(tabs, OwnerLabel, open, "Pick", answer.Lines.ToHashSet())
        {
            Multi = multi,
            Answer = (this, card),
            ThroughJoint = fromJoint ? LineChooserModel.PaidThroughJoint(tabs) : [],
        };
    }

    protected bool AsksForMoreLines(Question question, Answer answer)
    {
        answer.Press();
        if (!answer.More)
            return false;

        Active = new Card(question, answer, null, [], null) { Multi = true };
        return true;
    }

    public bool SeveralLines(Card card)
    {
        var lines = card.Answer.Lines;
        if (card.Multi || (card.Unsaved && lines.Count > 0))
            return true;

        return lines.Count > 1 && !LineChooser.Tabs(Words.Lines, card.Question.Latest.Transaction.Date)
            .SelectMany(tab => tab.Groups)
            .SelectMany(group => group.Lines)
            .Any(line => line.Ids.Count == lines.Count && line.Ids.All(lines.Contains));
    }

    public bool IsCost(long lineId) => Words.Lines.Any(line => line.Id == lineId && LineCosts.IsCost(line.Kind));

    public IReadOnlyList<Fit> FitsFor(Question question)
    {
        if (IngCardCsv.IsRepayment(question.Latest.Transaction))
            return [];

        var asked = question.Payments.Select(payment => payment.Id).ToHashSet();
        var earlier = Core.Questions.Examples(store.Payments().Where(payment => !asked.Contains(payment.Id)).ToList(), Words.Naming);
        return Fits.For(question, Words.Lines, earlier, Thought(question), Words.Naming, store.Accounts());
    }

    protected static bool ByItself(Question question) => ManyAnswers.Repeats(question);

    public virtual string NoRule => "This payment has nothing to make a rule from. Pennywise asks again next time.";

    public virtual string? OwnAccountNumber(Question question) => null;

    public string OwnerLabel(string owner) => AccountForm.Label(AccountForm.Owners(users), owner);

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
        answer.Lines = answer.Lines
            .Concat(answer.Whole.SelectMany(whole => whole.Split(','))
                .Select(id => long.TryParse(id, out var line) ? line : 0))
            .Distinct()
            .ToList();

        var reasons = answer.Other.Where(Answer.Reasons.Contains).Distinct().ToList();
        if (answer.Other.Contains(Answer.Else) && string.IsNullOrWhiteSpace(answer.Reason))
            return Ask(question, answer, Field.Reason,
                "Enter a reason why this is outside the budget.", "Enter a reason to save this");
        if (answer.Other.Contains(Answer.Transfer) && answer.Account is null)
            return AskAccount(question, answer);

        var filled = Filled(answer, reasons);
        var said = reasons.Count + (answer.Other.Contains(Answer.Else) ? 1 : 0);
        if (filled.Count > 1 || said > 1)
        {
            ShowFilled(answer);
            var both = filled.Count > 1 ? string.Join(" and ", filled) : "more than one reason";
            return Ask(question, answer, Field.Kind,
                $"You filled in {both}. Choose which one it is.", "Choose one kind of payment to save this");
        }

        if (answer.Lines.Count > 0)
        {
            var chosen = Choices(question).Where(line => answer.Lines.Contains(line.Id)).ToList();
            if (chosen.Count == 0 || chosen.Count != answer.Lines.Count)
                return Ask(question, answer, Field.Lines,
                    "Choose at least one budget line.", "Choose a budget line to save this");

            var lines = new RuleTarget.Lines(chosen.Select(line => line.Id).ToList());
            return Divide(question, answer, chosen, lines) is { } divided ? (lines, divided) : null;
        }

        if (answer.Account is { } account)
        {
            if (Others(question).All(other => other.Id != account))
                return AskAccount(question, answer);

            return (new RuleTarget.Transfer(account), Same(question, new Placement.Transfer(account)));
        }

        var reason = reasons.FirstOrDefault() ?? answer.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
            return Ask(question, answer, Field.Kind,
                "Choose a budget line, or why it is not in the budget.", "Choose a budget line or a reason to save this");

        return (new RuleTarget.Outside(reason), Same(question, new Placement.Outside(reason)));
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

    protected string? SaidOfCard(IReadOnlyList<ChangedParts> paired)
    {
        if (paired.Count == 0)
            return null;

        var cards = store.Accounts().Where(account => account.Kind == AccountKind.CreditCard)
            .Select(account => account.Id).ToHashSet();
        var ofCard = store.Payments().Where(payment => cards.Contains(payment.AccountId)).Select(payment => payment.Id)
            .ToHashSet();
        var changes = paired.Select(one => new CardChange(one.Id, one.Before, one.After)).ToList();
        var said = new List<string>();

        var repayments = changes.Count(card => card.NewTransfer && ofCard.Contains(card.Id));
        if (repayments > 0)
            said.Add($"Also a transfer now, on no budget line: {Repayments(repayments)}.");

        var transfers = changes.Count(card => card.NewTransfer && !ofCard.Contains(card.Id));
        var released = changes.Where(card => card.Released && !ofCard.Contains(card.Id)).Select(card => card.After).ToList();
        var also = $"Also a transfer now, on no budget line: {Count(transfers)} of that account";
        if (released.Count == 0 && transfers > 0)
        {
            said.Add($"{also}.");
        }
        else if (released.Count > 0)
        {
            var one = released.Count == 1;
            var open = released.Count(parts => parts.Count == 0);
            var now = open == released.Count ? one ? "is a question again" : "are questions again"
                : open == 0 ? one ? "is placed by a rule again" : "are placed by rules again"
                : "are asked or placed again";
            said.Add(transfers == 0
                ? $"No longer a repayment of the card: {Count(released.Count)} {now}."
                : $"{also}; {released.Count} other{(one ? "" : "s")} {now}.");
        }

        var asked = changes.Count(card => card.Released && ofCard.Contains(card.Id));
        if (asked > 0)
            said.Add($"Pennywise asks again which account paid {Repayments(asked)}.");

        return said.Count == 0 ? null : string.Join(' ', said);
    }

    private static string Repayments(int count) => count == 1 ? "1 repayment of the card" : $"{count} repayments of the card";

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
                $"The parts add up to {Dutch.Euro(total)}.\n" +
                $"That is {Dutch.Euro(Math.Abs(due - total))} {(total < due ? "too little" : "too much")}, so nothing is saved.",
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

    private static void ShowFilled(Answer answer)
    {
        if (answer.Account is not null && !answer.Other.Contains(Answer.Transfer))
            answer.Other.Add(Answer.Transfer);
        if (!string.IsNullOrWhiteSpace(answer.Reason) && !answer.Other.Contains(Answer.Else))
            answer.Other.Add(Answer.Else);
    }

    private static List<string> Filled(Answer answer, List<string> reasons)
    {
        var filled = new List<string>();
        if (answer.Lines.Count > 0)
            filled.Add("budget lines");
        if (answer.Account is not null)
            filled.Add("an own account");
        if (reasons.Count > 0 || !string.IsNullOrWhiteSpace(answer.Reason))
            filled.Add("a reason");

        return filled;
    }

    private static decimal? ReadPart(string? text) =>
        Dutch.TryAmount(text ?? "", out var amount) && amount >= 0m ? amount : null;

    private static List<(long, Placement)> Same(Question question, Placement placement) =>
        question.Payments.Select(payment => (payment.Id, placement)).ToList();

    private static List<(long, Placement)> Same(Question question, Func<BankTransaction, Placement> placement) =>
        question.Payments.Select(payment => (payment.Id, placement(payment.Transaction))).ToList();

    private (RuleTarget, List<(long, Placement)>)? AskAccount(Question question, Answer answer) =>
        Ask(question, answer, Field.Account,
            "Choose the own account of this transfer.", "Choose an own account to save this");

    protected (RuleTarget, List<(long, Placement)>)? Ask(
        Question question, Answer answer, Field field, string message, string todo)
    {
        Active = new Card(question, answer, new Problem(field, message, todo), [], null);
        return null;
    }
}
