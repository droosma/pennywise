using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record Guess(string Key, Together? Group, PersonDeposits? Person, Moved? Moved = null)
{
    public static Guess Of(Moved moved) => new($"{(moved.Earlier ? "earlier" : "moved")}:{moved.Payment.Id}", null, null, moved);

    public IEnumerable<StoredTransaction> Payments => Moved is { } moved ? [moved.Payment]
        : Group is { } group ? group.Others.Prepend(group.Payment)
        : Person!.Deposits.Select(deposit => deposit.Payment);
}

public sealed record GroupAnswer(
    string Id, string Guess, bool Yes, IReadOnlyList<long> Payments, IReadOnlyList<long> Groups,
    IReadOnlyList<string> Declined, IReadOnlyList<Payment> Saved, int? Shown = null)
{
    public SaidFor? SaidFor { get; init; }

    public string Meaning { get; init; } = "";
}

public sealed class TogetherVisit(
    IReadOnlyList<Guess> guesses, IReadOnlyList<Together> bills, IReadOnlySet<long> waiting)
{
    public IReadOnlyList<Guess> Guesses => guesses;

    public IReadOnlyList<Together> Bills => bills;

    public List<GroupAnswer> Answers { get; } = [];

    public (string Guess, string Message)? Refused { get; set; }

    public static TogetherVisit Of(Proposed proposed, IReadOnlySet<long> waiting) => new(
        proposed.Earlier.Select(Guess.Of)
            .Concat(proposed.Deposits.Select(person => new Guess(person.Key, null, person)))
            .Concat(Settled(proposed, together => together.With == PaidWith.PaidBack))
            .Concat(proposed.Moved.Select(Guess.Of))
            .Concat(Settled(proposed, together => together.With != PaidWith.PaidBack))
            .ToList(),
        proposed.Bills, waiting);

    public GroupAnswer? AnswerFor(Guess guess, long payment) => Answers
        .FirstOrDefault(answer => answer.Guess == guess.Key && answer.Payments.Contains(payment));

    public IReadOnlyList<long> Unanswered(Guess guess) => guess.Payments
        .Select(payment => payment.Id)
        .Where(id => AnswerFor(guess, id) is null)
        .ToList();

    public bool Open(
        Guess guess, long payment, IReadOnlySet<long> unplaced, IReadOnlySet<string> declined, IReadOnlySet<long> said)
    {
        if (AnswerFor(guess, payment) is not null)
            return false;

        if (guess.Moved is { } moved)
            return !said.Contains(payment) && (moved.Earlier || unplaced.Contains(payment));

        return guess.Group is null
            ? unplaced.Contains(payment) && !declined.Contains(PersonDeposits.Declined(payment))
            : !declined.Contains(guess.Key) && guess.Payments
                .Where(member => waiting.Contains(member.Id))
                .All(member => unplaced.Contains(member.Id));
    }

    private static IEnumerable<Guess> Settled(Proposed proposed, Func<Together, bool> which) => proposed.ToSettle
        .Where(which)
        .OrderByDescending(together => together.With)
        .Select(together => new Guess(Settlements.Key(together), together, null));
}

public sealed class TogetherVisits : Kept<TogetherVisit>;
