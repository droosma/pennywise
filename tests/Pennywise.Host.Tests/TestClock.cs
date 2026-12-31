namespace Pennywise.Host.Tests;

public sealed class TestClock : TimeProvider
{
    public DateTimeOffset? Fixed { get; set; }

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => Fixed ?? System.GetUtcNow();
}
