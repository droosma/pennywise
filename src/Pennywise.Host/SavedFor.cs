using Pennywise.Core;

namespace Pennywise.Host;

public sealed record SavedLine(long Id, string Group, string Name, AmountVersion Amount, decimal PerMonth,
    ReserveState? State, decimal Goal, bool Keeps, bool ThroughJoint, DateOnly? EnoughOn)
{
    public decimal There => State is null ? 0m : Math.Round(State.Balance, 2, MidpointRounding.AwayFromZero);

    public decimal Extra => State?.Extra ?? 0m;
}

public sealed record SavedAccount(long Id, string Name);

public sealed record SavedMoney(string Owner, IReadOnlyList<SavedAccount> Accounts, SavedAccount? Chosen, decimal ShouldBe,
    decimal? Balance, IReadOnlyList<ExpectedTransfer> Leaving);

public sealed record SavedFor(IReadOnlyList<SavedLine> Lines, SavedMoney? Money)
{
    public string Owner { get; init; } = BudgetView.Joint;

    public long? Seen { get; init; }

    public FillUp? FillUpOf(SavedLine line) => Seen is null ? null : ExtraReader.FillUpOf(Owner, line, Lines);

    public static IReadOnlyList<SavedLine> LinesOf(IReadOnlyList<BudgetLine> lines, string owner, DateOnly date,
        IReadOnlyDictionary<long, ReserveState> states, IReadOnlyDictionary<long, decimal> added, HouseholdMonths months) =>
        lines
            .Where(line => line.Owner == owner && line.SavesUp && line.On(date) is not null)
            .Select(line =>
            {
                var state = states.GetValueOrDefault(line.Id);
                return new SavedLine(line.Id, line.Group, line.Title, line.On(date)!,
                    added.TryGetValue(line.Id, out var counted) ? counted : line.PerMonth(date), state, line.Goal(date),
                    line.Kind == LineKind.Keep, line.ThroughJoint,
                    state is null ? null : Reserves.EnoughOn(line, state, date, months));
            })
            .OrderBy(line => line.Group, StringComparer.Ordinal)
            .ThenByDescending(line => line.Goal)
            .ThenBy(line => line.Name, StringComparer.Ordinal)
            .ToList();
}
