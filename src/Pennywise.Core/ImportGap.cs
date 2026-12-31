namespace Pennywise.Core;

public sealed record Period(DateOnly First, DateOnly Last);

public static class ImportGap
{
    internal const int QuietDays = 7;

    public static Period? Between(Period stored, Period file)
    {
        if (file.First.DayNumber - stored.Last.DayNumber > QuietDays)
        {
            return new Period(stored.Last, file.First);
        }

        return stored.First.DayNumber - file.Last.DayNumber > QuietDays
            ? new Period(file.Last, stored.First)
            : null;
    }

    public static IReadOnlyList<Period> Among(Period? stored, IEnumerable<Period> files)
    {
        var periods = files.Concat(stored is null ? [] : [stored]).OrderBy(period => period.First).ToList();
        var gaps = new List<Period>();
        for (var (index, covered) = (1, periods.FirstOrDefault()); index < periods.Count; index++)
        {
            var next = periods[index];
            if (Between(covered!, next) is { } gap)
                gaps.Add(gap);
            if (next.Last > covered!.Last)
                covered = covered with { Last = next.Last };
        }

        return gaps;
    }
}
