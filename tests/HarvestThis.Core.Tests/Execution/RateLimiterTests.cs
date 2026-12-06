using HarvestThis.Core.Execution;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests.Execution;

public class RateLimiterTests
{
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

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(limiter.TryAcquire("a.example")); // per-host spacing
        Assert.True(limiter.TryAcquire("b.example"));

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryAcquire("a.example"));
    }

    [Fact]
    public void Penalize_backs_off_exponentially()
    {
        var time = new FakeTimeProvider();
        var limiter = new RateLimiter(time)
        {
            GlobalMinSpacing = TimeSpan.Zero,
            PerHostMinSpacing = TimeSpan.FromMinutes(1),
        };

        limiter.Penalize("a.example");
        limiter.Penalize("a.example"); // 2 strikes => 4 minutes

        time.Advance(TimeSpan.FromMinutes(3));
        Assert.False(limiter.TryAcquire("a.example"));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryAcquire("a.example"));
    }
}
