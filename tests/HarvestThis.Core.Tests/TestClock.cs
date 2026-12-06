using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests;

internal static class TestClock
{
    /// <summary>A fake clock at the given local (= UTC) time on a fixed weekday.</summary>
    public static FakeTimeProvider At(int hour, int minute = 0)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, hour, minute, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        return time;
    }
}
