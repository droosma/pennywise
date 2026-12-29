namespace Pennywise.Core;

public sealed record Period(DateOnly First, DateOnly Last);

public static class ImportGap
{
    private const int QuietDays = 7;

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
}
