namespace Pennywise.Core;

public sealed record IncomeGap(DateOnly From, DateOnly? UpTo);

public static class IncomeGaps
{
    public static IReadOnlyList<IncomeGap> In(DateOnly start, IEnumerable<IncomePeriod> ofOnePerson)
    {
        var gaps = new List<IncomeGap>();
        var next = FirstDay(start);
        foreach (var income in ofOnePerson.Where(income => income.PerMonth > 0).OrderBy(income => income.From))
        {
            var from = FirstDay(income.From);
            var upTo = income.UpTo is { } end ? FirstDay(end) : (DateOnly?)null;
            if (upTo < next)
                continue;

            if (from > next)
                gaps.Add(new IncomeGap(next, from.AddMonths(-1)));
            if (upTo is not { } last)
                return gaps;

            next = last.AddMonths(1);
        }

        gaps.Add(new IncomeGap(next, null));
        return gaps;
    }

    private static DateOnly FirstDay(DateOnly date) => new(date.Year, date.Month, 1);
}
