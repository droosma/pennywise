using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class TogetherModel(
    TogetherProposals proposals, SettlementStore settlements, TransactionStore store, OpenQuestions open,
    ProposalStore thoughts, TogetherVisits visits, SavedNotices notices,
    BankNames names) : PageModel
{
    private HashSet<long> _unplaced = [];

    private IReadOnlySet<string> _declined = new HashSet<string>();

    public TogetherVisit Visit { get; private set; } = null!;

    public string VisitKey { get; private set; } = "";

    public TogetherWords Words { get; private set; } = null!;

    public Notice? Notice { get; private set; }

    public string? Message { get; private set; }

    public (string Guess, string Message)? Refused { get; private set; }

    public bool Open(Guess guess, long payment) => Visit.Open(guess, payment, _unplaced, _declined);

    public IReadOnlyList<long> Open(Guess guess) =>
        guess.Payments.Select(payment => payment.Id).Where(id => Open(guess, id)).ToList();

    public void OnGet(string? bezoek, string? melding, string? fout)
    {
        Notice = notices.Find(melding);
        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Words = new TogetherWords(store.Accounts(), names.Read());
        Look();
        if (visits.Find(bezoek) is { } visit)
        {
            (Visit, VisitKey) = (visit, bezoek!);
            lock (visit)
                (Refused, visit.Refused) = (visit.Refused, null);
        }
        else
        {
            Visit = TogetherVisit.Of(proposals.Read(), _unplaced);
            VisitKey = visits.Add(Visit);
        }
    }

    public IActionResult OnPostAnswer(string? visit, string? item, string? answer, long? month, int? months)
    {
        if (visits.Find(visit) is not { } found
            || found.Guesses.FirstOrDefault(guess => guess.Key == item) is not { } guess
            || answer is not ("yes" or "no"))
            return Old();

        lock (found)
        {
            Visit = found;
            Look();
            var payments = month is { } one
                ? guess.Payments.Select(payment => payment.Id).Where(id => id == one).ToList()
                : found.Unanswered(guess).Where(id => guess.Group is not null || Open(guess, id)).ToList();
            var repeated = payments.Count == 0
                && found.Answers.Any(given => given.Guess == guess.Key && given.Shown == months);
            var asShown = guess.Group is not null || month is not null || payments.Count == months;
            if (!asShown && !repeated)
            {
                found.Refused = (guess.Key, "Nothing is saved: a month was answered already.");
                return Back(visit!, Anchor(found, guess, month));
            }

            if (guess.Person?.Deposits.FirstOrDefault(deposit => deposit.Payment.Id == month) is { } asked
                && found.AnswerFor(guess, asked.Payment.Id) is null && !Open(guess, asked.Payment.Id))
            {
                found.Refused = (guess.Key, $"Nothing is saved: {Dutch.Month(asked.Month.Month)} was answered already.");
                return Back(visit!, Anchor(found, guess, null));
            }

            if (payments.Count > 0 && payments.All(id => Open(guess, id)))
            {
                try
                {
                    found.Answers.Add(Save(guess, answer == "yes", payments) with { Shown = months });
                }
                catch (InvalidOperationException refused)
                {
                    found.Refused = (guess.Key, refused.Message);
                    return Back(visit!, Anchor(found, guess, month));
                }
            }

            Look();
            return Back(visit!, Next(found, guess, month));
        }
    }

    public IActionResult OnPostUndo(string? visit, string? answer, long? month)
    {
        if (visits.Find(visit) is not { } found)
            return Old();

        lock (found)
        {
            if (found.Answers.FirstOrDefault(given => given.Id == answer) is not { } given)
                return Old();

            var guess = found.Guesses.Single(guess => guess.Key == given.Guess);
            if (month is { } asked && !given.Payments.Contains(asked))
                return Back(visit!, Anchor(found, guess, asked));

            var undone = guess.Group is null && month is { } one ? Only(given, one) : given;
            var at = guess.Group is null && undone.Payments.Count < guess.Payments.Count()
                ? undone.Payments[0]
                : (long?)null;
            if (undone.Saved.Count > 0 && store.Undo(undone.Saved, null) is null)
            {
                found.Refused = (guess.Key, "Not undone: somebody changed a deposit after it. Nothing is changed.");
                return Back(visit!, Anchor(found, guess, null));
            }

            foreach (var group in undone.Groups)
                settlements.Undo(group);
            settlements.Allow(undone.Declined);

            var index = found.Answers.IndexOf(given);
            found.Answers.RemoveAt(index);
            if (undone.Payments.Count < given.Payments.Count)
                found.Answers.Insert(index, Without(given, undone.Payments[0]));

            return Back(visit!, Anchor(found, guess, at));
        }
    }

    private static GroupAnswer Only(GroupAnswer answer, long month) => answer with
    {
        Payments = [month],
        Declined = answer.Declined.Where(key => key == PersonDeposits.Declined(month)).ToList(),
        Saved = answer.Saved.Where(payment => payment.Id == month).ToList(),
    };

    private static GroupAnswer Without(GroupAnswer answer, long month) => answer with
    {
        Payments = answer.Payments.Where(id => id != month).ToList(),
        Declined = answer.Declined.Where(key => key != PersonDeposits.Declined(month)).ToList(),
        Saved = answer.Saved.Where(payment => payment.Id != month).ToList(),
    };

    private GroupAnswer Save(Guess guess, bool yes, IReadOnlyList<long> payments)
    {
        var id = Guid.NewGuid().ToString("N");
        var userId = CurrentUser.From(User)!.Id;
        if (!yes)
        {
            IReadOnlyList<string> keys = guess.Group is null
                ? payments.Select(PersonDeposits.Declined).ToList()
                : [guess.Key];
            settlements.Decline(keys, userId);
            return new GroupAnswer(id, guess.Key, false, payments, [], keys, []);
        }

        var deposits = guess.Person?.Deposits.Where(deposit => payments.Contains(deposit.Payment.Id)).ToList() ?? [];
        var before = open.Unplaced();
        var groups = settlements.Settle(guess.Group is { } group ? [group] : [], userId, deposits
            .Select(deposit => (deposit.Payment.Id, new Placement.Deposit(deposit.Person, deposit.Month))).ToList());

        var waiting = open.Unplaced().Select(payment => payment.Id).ToHashSet();
        var placed = before.Where(payment => !waiting.Contains(payment.Id)).Select(payment => payment.Id).ToHashSet();
        foreach (var question in Questions.Group(before)
            .Where(question => question.Payments.All(payment => placed.Contains(payment.Id))))
        {
            thoughts.Forget(Questions.Key(question));
        }

        var deposited = deposits.Select(deposit => deposit.Payment.Id).ToHashSet();
        var saved = store.Payments().Where(payment => deposited.Contains(payment.Id)).ToList();
        return new GroupAnswer(id, guess.Key, true, payments, groups, [], saved);
    }

    private void Look()
    {
        _unplaced = store.Unplaced().Select(payment => payment.Id).ToHashSet();
        _declined = settlements.Declined();
    }

    private string Next(TogetherVisit visit, Guess answered, long? month)
    {
        var all = visit.Guesses.ToList();
        var from = all.IndexOf(answered);
        if (month is not null)
        {
            var months = answered.Payments.Select(payment => payment.Id).ToList();
            var at = months.IndexOf(month.Value);
            var later = months.Skip(at + 1).Concat(months.Take(at)).Where(id => Open(answered, id)).ToList();
            if (later.Count > 0)
                return $"m{later[0]}";
        }

        var next = all.Skip(from + 1).Concat(all.Take(from)).FirstOrDefault(guess => Open(guess).Count > 0);
        return next is null ? Anchor(visit, answered, month) : Anchor(visit, next, null);
    }

    private static string Anchor(TogetherVisit visit, Guess guess, long? month) =>
        month is { } payment ? $"m{payment}" : $"q{visit.Guesses.ToList().IndexOf(guess)}";

    private RedirectResult Back(string visit, string anchor) =>
        Redirect($"{Url.Page("Together", new { bezoek = visit })}#{anchor}");

    private RedirectToPageResult Old() => RedirectToPage(new
    {
        melding = notices.Add(new Notice(["This page is old. Nothing is changed. Try again."])),
    });
}
