using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>One clock per workspace. It once fell back to UTC on the live server without a word: 5½ hours behind India.</summary>
public class ClockTests
{
    private sealed class At(string utc) : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(utc); }

    [Theory]
    [InlineData("Asia/Kolkata", "2026-12-23T11:10:00Z", 16, "2026-12-23")] // 4:40 in the afternoon in India
    [InlineData("Asia/Kolkata", "2026-12-23T19:00:00Z", 0, "2026-12-24")]  // already tomorrow
    [InlineData("Not/AZone", "2026-12-23T19:00:00Z", 0, "2026-12-24")]     // an unknown name means India, never UTC
    [InlineData("America/New_York", "2026-12-23T03:00:00Z", 22, "2026-12-22")]
    public void The_day_and_hour_follow_the_workspace(string zone, string utc, int hour, string day)
    {
        var ws = new Workspace { Name = "x", TimeZone = zone };
        Assert.Equal(hour, WorkCalendar.LocalNow(ws, new At(utc)).Hour);
        Assert.Equal(DateOnly.Parse(day), WorkCalendar.Today(ws, new At(utc)));
    }
}
