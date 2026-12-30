namespace Pennywise.Core;

public sealed record Offer(BudgetLine Line, AmountVersion Now, bool OtherPart, bool Ticked);

public static class Together
{
    public static IReadOnlyList<Offer> Offers(IReadOnlyList<BudgetLine> lines, long id, DateOnly date,
        IReadOnlyCollection<string> persons, IReadOnlyDictionary<(long Line, long Other), bool> lastTime)
    {
        var line = lines.SingleOrDefault(other => other.Id == id);
        if (line?.On(date) is not { } now)
            return [];

        return lines
            .Where(other => other.Id != id && other.Owner == line.Owner && other.Kind == line.Kind
                && other.On(date) is { } theirs && (theirs.Amount, theirs.Rhythm) == (now.Amount, now.Rhythm))
            .Select(other => Offer(line, other, date, persons, lastTime))
            .OfType<Offer>()
            .OrderByDescending(offer => offer.OtherPart)
            .ToList();
    }

    private static Offer? Offer(BudgetLine line, BudgetLine other, DateOnly date, IReadOnlyCollection<string> persons,
        IReadOnlyDictionary<(long Line, long Other), bool> lastTime)
    {
        var sameGroup = other.Group == line.Group;
        var otherPart = sameGroup && other.Name == line.Name && line.Part is not null && other.Part is not null
            && other.Part != line.Part;
        var loose = sameGroup && line.Part is null && other.Part is null;
        var known = lastTime.TryGetValue((line.Id, other.Id), out var ticked);
        if (!otherPart && !loose && !(known && ticked))
            return null;

        if (!known)
            ticked = otherPart && IsPerson(line.Part!) && IsPerson(other.Part!);

        return new Offer(other, other.On(date)!, otherPart, ticked);

        bool IsPerson(string part) => persons.Contains(part, StringComparer.OrdinalIgnoreCase);
    }
}
