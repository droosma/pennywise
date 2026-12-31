using Pennywise.Core;

namespace Pennywise.Host;

public sealed record Guess(string Key, Together? Group, PersonDeposits? Person)
{
    public IEnumerable<StoredTransaction> Payments => Group is { } group
        ? group.Others.Prepend(group.Payment)
        : Person!.Deposits.Select(deposit => deposit.Payment);
}

public sealed record GroupAnswer(
    string Id, string Guess, bool Yes, IReadOnlyList<long> Payments, IReadOnlyList<long> Groups,
    IReadOnlyList<string> Declined, IReadOnlyList<Payment> Saved, int? Shown = null);

public sealed class TogetherVisit(
    IReadOnlyList<Guess> guesses, IReadOnlyList<Together> bills, IReadOnlySet<long> waiting)
{
    public IReadOnlyList<Guess> Guesses => guesses;

    public IReadOnlyList<Together> Bills => bills;

    public List<GroupAnswer> Answers { get; } = [];

    public (string Guess, string Message)? Refused { get; set; }

    public static TogetherVisit Of(Proposed proposed, IReadOnlySet<long> waiting) => new(
        proposed.Deposits.Select(person => new Guess(person.Key, null, person))
            .Concat(proposed.ToSettle.OrderBy(together => Order(together.With))
                .Select(together => new Guess(Settlements.Key(together), together, null)))
            .ToList(),
        proposed.Bills, waiting);

    public GroupAnswer? AnswerFor(Guess guess, long payment) => Answers
        .FirstOrDefault(answer => answer.Guess == guess.Key && answer.Payments.Contains(payment));

    public IReadOnlyList<long> Unanswered(Guess guess) => guess.Payments
        .Select(payment => payment.Id)
        .Where(id => AnswerFor(guess, id) is null)
        .ToList();

    public bool Open(Guess guess, long payment, IReadOnlySet<long> unplaced, IReadOnlySet<string> declined)
    {
        if (AnswerFor(guess, payment) is not null)
            return false;

        return guess.Group is null
            ? unplaced.Contains(payment) && !declined.Contains(PersonDeposits.Declined(payment))
            : !declined.Contains(guess.Key) && guess.Payments
                .Where(member => waiting.Contains(member.Id))
                .All(member => unplaced.Contains(member.Id));
    }

    private static int Order(PaidWith with) => with switch
    {
        PaidWith.PaidBack => 0,
        PaidWith.FromPot => 1,
        PaidWith.PassedOn => 2,
        _ => 3,
    };
}

public sealed class TogetherVisits : Kept<TogetherVisit>;
