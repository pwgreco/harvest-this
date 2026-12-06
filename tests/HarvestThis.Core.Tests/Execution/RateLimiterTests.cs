using HarvestThis.Core.Execution;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests.Execution;

public class RateLimiterTests
{
    [Fact]
    public void Defaults_are_polite()
    {
        var limiter = new RateLimiter(new FakeTimeProvider());
        Assert.True(limiter.PerHostMinSpacing >= TimeSpan.FromSeconds(15));
        Assert.True(limiter.GlobalMinSpacing >= TimeSpan.FromSeconds(1));
        Assert.True(limiter.PerHostHourlyCap <= 60);
        Assert.True(limiter.BaseBackoff >= TimeSpan.FromMinutes(1));
        Assert.True(limiter.BaseBlockBackoff >= TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Enforces_global_and_per_host_spacing()
    {
        var time = new FakeTimeProvider();
        var limiter = new RateLimiter(time)
        {
            GlobalMinSpacing = TimeSpan.FromSeconds(10),
            PerHostMinSpacing = TimeSpan.FromMinutes(1),
        };

        Assert.True(limiter.TryAcquire("a.example"));
        Assert.False(limiter.TryAcquire("b.example")); // global spacing
        Assert.Equal(TimeSpan.FromSeconds(10), limiter.TimeUntilAllowed("b.example"));

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(limiter.TryAcquire("a.example")); // per-host spacing
        Assert.Equal(TimeSpan.FromSeconds(50), limiter.TimeUntilAllowed("a.example"));
        Assert.True(limiter.TryAcquire("b.example"));

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.Zero, limiter.TimeUntilAllowed("a.example"));
        Assert.True(limiter.TryAcquire("a.example"));
    }

    [Fact]
    public void Per_host_hourly_cap_is_a_rolling_window()
    {
        var time = new FakeTimeProvider();
        var limiter = new RateLimiter(time)
        {
            GlobalMinSpacing = TimeSpan.Zero,
            PerHostMinSpacing = TimeSpan.FromSeconds(1),
            PerHostHourlyCap = 3,
        };

        for (var i = 0; i < 3; i++)
        {
            Assert.True(limiter.TryAcquire("a.example"));
            time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.False(limiter.TryAcquire("a.example"));
        Assert.True(limiter.TryAcquire("b.example")); // other hosts unaffected
        Assert.Equal(TimeSpan.FromMinutes(57), limiter.TimeUntilAllowed("a.example"));

        time.Advance(TimeSpan.FromMinutes(57));
        Assert.True(limiter.TryAcquire("a.example"));
    }

    [Fact]
    public void Penalize_backs_off_exponentially_and_success_resets()
    {
        var time = new FakeTimeProvider();
        var limiter = new RateLimiter(time)
        {
            GlobalMinSpacing = TimeSpan.Zero,
            BaseBackoff = TimeSpan.FromMinutes(2),
        };

        limiter.Penalize("a.example"); // 2 min
        limiter.Penalize("a.example"); // 4 min
        time.Advance(TimeSpan.FromMinutes(3));
        Assert.False(limiter.TryAcquire("a.example"));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryAcquire("a.example"));

        limiter.ReportSuccess("a.example");
        time.Advance(TimeSpan.FromMinutes(1));
        limiter.Penalize("a.example"); // back to 2 min
        Assert.Equal(TimeSpan.FromMinutes(2), limiter.TimeUntilAllowed("a.example"));
    }

    [Fact]
    public void Blocks_back_off_much_longer_than_throttles()
    {
        var limiter = new RateLimiter(new FakeTimeProvider()) { GlobalMinSpacing = TimeSpan.Zero };
        limiter.Penalize("a.example", blocked: true);
        Assert.Equal(limiter.BaseBlockBackoff, limiter.TimeUntilAllowed("a.example"));
    }

    [Fact]
    public void Retry_after_is_honored_when_longer_than_backoff()
    {
        var limiter = new RateLimiter(new FakeTimeProvider()) { GlobalMinSpacing = TimeSpan.Zero };
        limiter.Penalize("a.example", retryAfter: TimeSpan.FromMinutes(45));
        Assert.Equal(TimeSpan.FromMinutes(45), limiter.TimeUntilAllowed("a.example"));

        limiter.Penalize("b.example", retryAfter: TimeSpan.FromSeconds(10)); // shorter: backoff wins
        Assert.Equal(limiter.BaseBackoff, limiter.TimeUntilAllowed("b.example"));
    }

    [Fact]
    public void Backoff_is_capped_and_cannot_overflow()
    {
        var limiter = new RateLimiter(new FakeTimeProvider())
        {
            MaxBackoff = TimeSpan.FromHours(6),
            BaseBackoff = TimeSpan.FromDays(30), // absurd setting must not wrap negative
        };
        for (var i = 0; i < 100; i++)
        {
            limiter.Penalize("a.example");
        }

        Assert.Equal(TimeSpan.FromHours(6), limiter.TimeUntilAllowed("a.example"));
    }

    [Fact]
    public void Report_maps_outcomes_to_backoff_as_a_navigation_gate()
    {
        var time = new FakeTimeProvider();
        var gate = new RateLimiter(time)
        {
            GlobalMinSpacing = TimeSpan.Zero,
            PerHostMinSpacing = TimeSpan.Zero,
            BaseBackoff = TimeSpan.FromMinutes(2),
            BaseBlockBackoff = TimeSpan.FromMinutes(30),
        };

        gate.Report("t.example", new ExecutionResult(ExecutionOutcome.Throttled));
        Assert.Equal(TimeSpan.FromMinutes(2), gate.TimeUntilAllowed("t.example"));

        gate.Report("b.example", new ExecutionResult(ExecutionOutcome.Blocked));
        Assert.Equal(TimeSpan.FromMinutes(30), gate.TimeUntilAllowed("b.example"));

        gate.Report("r.example", new ExecutionResult(ExecutionOutcome.Throttled, RetryAfter: TimeSpan.FromMinutes(10)));
        Assert.Equal(TimeSpan.FromMinutes(10), gate.TimeUntilAllowed("r.example"));

        gate.Report("f.example", new ExecutionResult(ExecutionOutcome.Failed));
        Assert.Equal(TimeSpan.Zero, gate.TimeUntilAllowed("f.example"));

        // Success clears the strike count, so the next throttle starts from the base again.
        time.Advance(TimeSpan.FromMinutes(2));
        gate.Report("t.example", new ExecutionResult(ExecutionOutcome.Success));
        gate.Report("t.example", new ExecutionResult(ExecutionOutcome.Throttled));
        Assert.Equal(TimeSpan.FromMinutes(2), gate.TimeUntilAllowed("t.example"));
    }
}
