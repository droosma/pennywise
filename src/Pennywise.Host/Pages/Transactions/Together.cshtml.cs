using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record LineButton(string Value, string Name, string Group, string? Person);

public sealed record WhatFor(
    IReadOnlyList<LineButton> Best, LineChooserModel Chooser, IReadOnlyList<string> Deposits, bool? Always);

[ExpiredForm]
public sealed class TogetherModel(
    TogetherProposals proposals, SettlementStore settlements, TransactionStore store, OpenQuestions open,
    ProposalStore thoughts, TogetherVisits visits, SavedNotices notices,
    BankNames names, BudgetStore budget, RuleStore rules, Users users, DepositReader deposits,
    Importer importer) : PageModel
{
    private const string SamenPage = "/transacties/samen";
    private const string LinesChoice = "lines:";
    private const string DepositChoice = "deposit:";
    private const string OutsideChoice = "outside";

    private HashSet<long> _unplaced = [];

    private HashSet<long> _said = [];

    private PlacementWords _lines = null!;

    private IReadOnlyList<Payment> _payments = [];

    private IReadOnlySet<string> _declined = new HashSet<string>();

    public TogetherVisit Visit { get; private set; } = null!;

    public string VisitKey { get; private set; } = "";

    public TogetherWords Words { get; private set; } = null!;

    public Notice? Notice { get; private set; }

    public IReadOnlyList<EventGuess> EventGuesses { get; private set; } = [];

    public string Name(Payment payment) => names.Read().Of(payment.Transaction).Title;

    public string? Message { get; private set; }

    public (string Guess, string Message)? Refused { get; private set; }

    public bool Open(Guess guess, long payment) => Visit.Open(guess, payment, _unplaced, _declined, _said);

    public IReadOnlyList<long> Open(Guess guess) =>
        guess.Payments.Select(payment => payment.Id).Where(id => Open(guess, id)).ToList();

    public void OnGet(string? bezoek, string? melding, string? fout)
    {
        Notice = notices.Find(melding);
        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        Words = new TogetherWords(store.Accounts(), names.Read());
        Look();
        EventGuesses = proposals.Read().Events;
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

    public IActionResult OnPostNotEvent(string? key)
    {
        if (proposals.Read().Events.FirstOrDefault(guess => guess.Key == key) is not { } guess)
            return Old();

        var keys = guess.EventId is { } id
            ? guess.Payments.Select(payment => Core.Events.MoreKey(id, payment.Id)).ToList()
            : [guess.Key];
        settlements.Decline(keys, CurrentUser.From(User)!.Id);
        var melding = notices.Add(new Notice([$"{guess.Title} is not proposed again."])
        {
            Stays = true,
            Undo = new PostedUndo($"{SamenPage}?handler=EventAgain",
                new Dictionary<string, string> { ["keys"] = string.Join('|', keys) }),
        });
        return Redirect($"{SamenPage}?melding={melding}");
    }

    public IActionResult OnPostEventAgain(string? keys)
    {
        settlements.Allow((keys ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries));
        return Redirect($"{SamenPage}?melding={notices.Add(new Notice(["It is proposed again."]))}");
    }

    public IActionResult OnPostAnswer(string? visit, string? item, string? answer, long? month, int? months)
    {
        if (visits.Find(visit) is not { } found
            || found.Guesses.FirstOrDefault(guess => guess.Key == item) is not { } guess
            || guess.Moved is not null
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

    public WhatFor AskFor(Moved moved, int index)
    {
        var question = QuestionOf(moved);
        var latest = question.Latest.Transaction;
        var earlier = Core.Questions.Examples(
            _payments.Where(payment => payment.Id != moved.Payment.Id).ToList(), _lines.Naming);
        var fits = Fits.Moved(question, Words.Accounts(moved), _lines.Lines, earlier, _lines.Naming);
        var best = fits
            .Select(fit =>
            {
                var first = _lines.Lines.First(line => line.Id == fit.LineIds[0]);
                return Button(fit.LineIds, fit.Name, first.Group, first.Owner);
            })
            .ToList();
        return new WhatFor(
            best,
            Chooser(moved, fits, index),
            DepositsFor(moved),
            question.Conditions is null ? null : ByItself(question));
    }

    private LineChooserModel Chooser(Moved moved, IReadOnlyList<Fit> fits, int index)
    {
        var payment = moved.Payment;
        var tabs = LineChooser.Tabs(_lines.Lines, payment.Transaction.Date);
        var earlier = fits.Where(fit => fit.Why == Fits.LastTime).SelectMany(fit => fit.LineIds).ToList();
        var open = LineChooser.FirstTab(
            deposits.WhoPaid(payment.AccountId, payment.Transaction), earlier, tabs, _lines.Lines);
        var fromJoint = store.Accounts().Any(account =>
            account.Id == payment.AccountId && account.Kind is AccountKind.Joint or AccountKind.Bills);

        return new LineChooserModel(tabs, owner => AccountForm.Label(AccountForm.Owners(users), owner), open, "line",
            new HashSet<long>())
        {
            Id = $"q{index}-tab",
            ThroughJoint = fromJoint ? LineChooserModel.PaidThroughJoint(tabs) : [],
        };
    }

    public IActionResult OnPostFor(string? visit, string? item, string? choice, string? line, bool always)
    {
        choice ??= line is null ? null : LinesChoice + line;
        if (visits.Find(visit) is not { } found
            || found.Guesses.FirstOrDefault(guess => guess.Key == item) is not { Moved: { } moved } guess
            || choice is null)
            return Old();

        lock (found)
        {
            Visit = found;
            Words = new TogetherWords(store.Accounts(), names.Read());
            Look();
            if (Open(guess, moved.Payment.Id))
            {
                try
                {
                    if (Say(guess, moved, choice, always) is not { } answer)
                        return Old();

                    found.Answers.Add(answer);
                }
                catch (InvalidOperationException refused)
                {
                    found.Refused = (guess.Key, refused.Message);
                    return Back(visit!, Anchor(found, guess, null));
                }
                catch (ArgumentException)
                {
                    return Old();
                }
            }

            Look();
            return Back(visit!, Next(found, guess, null));
        }
    }

    private static Question QuestionOf(Moved moved) => Core.Questions.Group(
        [new OpenPayment(moved.Payment.Id, moved.Payment.AccountId, moved.Payment.Transaction)])[0];

    private static bool ByItself(Question question) =>
        !string.IsNullOrWhiteSpace(question.Latest.Transaction.CreditorId);

    private LineButton Button(IReadOnlyList<long> ids, string name, string group, string owner)
    {
        var person = owner == BudgetView.Joint ? null : AccountForm.Label(AccountForm.Owners(users), owner);
        return new LineButton(LinesChoice + string.Join(',', ids), name, group, person);
    }

    private IReadOnlyList<string> DepositsFor(Moved moved)
    {
        var joint = store.Accounts()
            .Any(account => account.Id == moved.Payment.AccountId && account.Kind == AccountKind.Joint);
        if (!joint || moved.Payment.Transaction.Amount <= 0 || deposits.Persons() is not { Count: > 0 } persons)
            return [];

        var fits = deposits.Payers()(moved.Payment.Transaction).Where(persons.Contains).ToList();
        return fits.Count > 0 ? fits : persons;
    }

    private GroupAnswer? Say(Guess guess, Moved moved, string choice, bool always)
    {
        var payment = moved.Payment.Transaction;
        var question = QuestionOf(moved);
        RuleTarget target;
        Placement? placement;
        AmountRange? amounts = null;
        string meaning;
        if (choice.StartsWith(LinesChoice, StringComparison.Ordinal))
        {
            var ids = choice[LinesChoice.Length..].Split(',')
                .Select(id => long.TryParse(id, out var line) ? line : 0)
                .ToList();
            if (Rules.Running(ids, _lines.Lines, payment.Date) is not { } chosen || chosen.Count != ids.Count)
                return null;

            target = new RuleTarget.Lines(chosen.Select(line => line.Id).ToList());
            placement = new Placement.OnLines(Split.ByBudget(payment.Amount, chosen, payment.Date));
            meaning = string.Join(" and ", chosen.Select(line => _lines.Line(line.Id)));
        }
        else if (choice.StartsWith(DepositChoice, StringComparison.Ordinal))
        {
            var person = choice[DepositChoice.Length..];
            if (!DepositsFor(moved).Contains(person))
                return null;

            target = new RuleTarget.Deposit(person);
            placement = new Placement.Deposit(person, DepositMatch.MonthOf(payment.Date, payment.Description, budget.Calendar()));
            amounts = new AmountRange(
                Math.Floor(payment.Amount * 90) / 100, Math.Ceiling(payment.Amount * 110) / 100);
            meaning = $"monthly deposit of {person}";
        }
        else if (choice == OutsideChoice)
        {
            var reason = Words.Outside(moved);
            target = new RuleTarget.Outside(Words.OutsideAlways);
            placement = moved.Earlier ? null : new Placement.Outside(reason);
            meaning = "not in the budget";
        }
        else
        {
            return null;
        }

        var rule = always && question.Conditions is { } conditions
            ? conditions with { Target = target, Amounts = amounts }
            : null;
        if (store.SayWhatFor(moved, placement, rule, CurrentUser.From(User)!.Id) is not { } said)
            throw new InvalidOperationException("This payment is answered already. Nothing is changed.");

        thoughts.Forget(Core.Questions.Key(question));
        if (rule is not null)
        {
            importer.PlaceUnplaced();
            meaning += rules.All().Any(known => Rules.SameConditions(known, rule))
                ? ". From now on this is done by itself"
                : "";
        }

        return new GroupAnswer(
            Guid.NewGuid().ToString("N"), guess.Key, true, [moved.Payment.Id], [], [], [])
        {
            SaidFor = said,
            Meaning = meaning,
        };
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
            if (given.SaidFor is { } said)
            {
                if (!store.TakeBack(said))
                {
                    found.Refused = (guess.Key, "Not undone: somebody changed this payment after it. Nothing is changed.");
                    return Back(visit!, Anchor(found, guess, null));
                }

                found.Answers.Remove(given);
                return Back(visit!, Anchor(found, guess, null));
            }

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
        _payments = store.Payments();
        _said = store.Linked().Select(link => link.PaymentId).ToHashSet();
        _lines = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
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
        melding = notices.Add(Notice.Refused(["This page is old, so nothing is changed. Try again."])),
    });
}
