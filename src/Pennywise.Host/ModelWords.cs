namespace Pennywise.Host;

public static class ModelWords
{
    public static string? State(ModelState state, TimeProvider time)
    {
        switch (state)
        {
            case ModelState.Working working:
                return $"Model: busy, {working.Done} of {working.Total}";
            case ModelState.Away away:
                var since = TimeZoneInfo.ConvertTime(away.Since, time.LocalTimeZone);
                var day = DateOnly.FromDateTime(since.DateTime);
                var date = day == BudgetForms.Today(time) ? "" : $"{Dutch.Date(day)}, ";
                return $"Model: not reachable since {date}{since:HH\\:mm}";
            default:
                return null;
        }
    }
}
