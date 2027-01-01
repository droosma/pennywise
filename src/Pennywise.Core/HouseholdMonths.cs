namespace Pennywise.Core;

public sealed record HouseholdMonths
{
    public const int HighestDay = 28;
    public const int LastDay = 31;

    private const int NamedNextFrom = 16;
    private const int DepositEarlyDays = 10;

    public HouseholdMonths(int day)
    {
        if (!IsDay(day))
        {
            throw new ArgumentOutOfRangeException(nameof(day), day, "A month starts on day 1 to 28, or on the last day.");
        }

        Day = day;
    }

    public static HouseholdMonths Calendar { get; } = new(1);

    public int Day { get; }

    public bool IsCalendar => Day == 1;

    public static bool IsDay(int day) => day is (>= 1 and <= HighestDay) or LastDay;

    public DateOnly StartOf(DateOnly month)
    {
        var first = FirstOf(month);
        if (IsCalendar)
        {
            return first;
        }

        var holding = Day >= NamedNextFrom ? first.AddMonths(-1) : first;
        var start = new DateOnly(holding.Year, holding.Month, Math.Min(Day, DateTime.DaysInMonth(holding.Year, holding.Month)));
        while (!IsWorkday(start))
        {
            start = start.AddDays(-1);
        }

        return start;
    }

    public DateOnly EndOf(DateOnly month) => StartOf(FirstOf(month).AddMonths(1)).AddDays(-1);

    public DateOnly Of(DateOnly date)
    {
        var month = FirstOf(date).AddMonths(1);
        while (StartOf(month) > date)
        {
            month = month.AddMonths(-1);
        }

        return month;
    }

    public DateOnly NextStartAfter(DateOnly date) => StartOf(Of(date).AddMonths(1));

    public DateOnly OfDeposit(DateOnly date) => IsCalendar
        ? FirstOf(date).AddMonths(date.Day >= NamedNextFrom ? 1 : 0)
        : Of(date.AddDays(DepositEarlyDays));

    public static int Between(DateOnly first, DateOnly last) => (last.Year - first.Year) * 12 + last.Month - first.Month;

    private static bool IsWorkday(DateOnly date) =>
        date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !IsHoliday(date);

    private static bool IsHoliday(DateOnly date)
    {
        var easter = Easter(date.Year);
        var kingsDay = new DateOnly(date.Year, 4, 27);
        if (kingsDay.DayOfWeek == DayOfWeek.Sunday)
        {
            kingsDay = kingsDay.AddDays(-1);
        }

        return (date.Month, date.Day) is (1, 1) or (12, 25) or (12, 26)
            || date == kingsDay
            || date == easter.AddDays(1)
            || date == easter.AddDays(39)
            || date == easter.AddDays(50);
    }

    private static DateOnly Easter(int year)
    {
        var golden = year % 19;
        var century = year / 100;
        var rest = year % 100;
        var epact = (19 * golden + century - century / 4 - (century - (century + 8) / 25 + 1) / 3 + 15) % 30;
        var weekday = (32 + 2 * (century % 4) + 2 * (rest / 4) - epact - rest % 4) % 7;
        var shift = (golden + 11 * epact + 22 * weekday) / 451;
        var days = epact + weekday - 7 * shift + 114;
        return new DateOnly(year, days / 31, days % 31 + 1);
    }

    private static DateOnly FirstOf(DateOnly date) => new(date.Year, date.Month, 1);
}
