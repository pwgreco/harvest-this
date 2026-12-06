using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;

namespace HarvestThis.Core.Tests.Activity;

public class ActivityLogTests
{
    private static NoiseAction Action(string q) =>
        new(NoiseKind.Search, new Uri($"https://www.google.com/search?q={q}"), "search", q);

    [Fact]
    public void Records_newest_first_and_counts_by_outcome()
    {
        var log = new ActivityLog(TestClock.At(10));
        log.Record(Action("a"), ExecutionOutcome.Success);
        log.Record(Action("b"), ExecutionOutcome.Blocked);
        log.Record(Action("c"), ExecutionOutcome.Success);

        Assert.Equal(["c", "b", "a"], log.Recent().Select(e => e.Query));
        Assert.Equal(new ActivityTotals(2, 0, 1, 0), log.Today());
        Assert.Equal("c", log.Last()!.Query);
        Assert.Equal("www.google.com", log.Last()!.Host);
    }

    [Fact]
    public void Keeps_only_the_most_recent_entries()
    {
        var log = new ActivityLog(TestClock.At(10), capacity: 3);
        foreach (var q in new[] { "a", "b", "c", "d" })
        {
            log.Record(Action(q), ExecutionOutcome.Success);
        }

        Assert.Equal(["d", "c", "b"], log.Recent().Select(e => e.Query));
        Assert.Equal(4, log.Today().Total); // totals are not limited by capacity
    }

    [Fact]
    public void Totals_reset_at_midnight()
    {
        var time = TestClock.At(23);
        var log = new ActivityLog(time);
        log.Record(Action("a"), ExecutionOutcome.Success);
        time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, log.Today().Total);
        Assert.Single(log.Recent()); // history stays visible
    }

    [Fact]
    public void Changed_fires_on_record_and_fault()
    {
        var log = new ActivityLog(TestClock.At(10));
        var count = 0;
        log.Changed += () => count++;
        log.Record(Action("a"), ExecutionOutcome.Success);
        log.RecordFault(new InvalidOperationException("boom"));
        Assert.Equal(2, count);
        Assert.Equal("InvalidOperationException: boom", log.LastFault()!.Value.Message);
    }

    [Fact]
    public void Version_increments_on_every_change()
    {
        var log = new ActivityLog(TestClock.At(10));
        var v0 = log.Version;
        log.Record(Action("a"), ExecutionOutcome.Success);
        log.RecordFault(new InvalidOperationException());
        Assert.Equal(v0 + 2, log.Version);
    }

    [Fact]
    public void Throwing_subscriber_does_not_break_writer_or_other_subscribers()
    {
        var log = new ActivityLog(TestClock.At(10));
        var reached = false;
        log.Changed += () => throw new InvalidOperationException("ui gone");
        log.Changed += () => reached = true;

        log.Record(Action("a"), ExecutionOutcome.Success);
        Assert.True(reached);
        Assert.Single(log.Recent());
    }

    [Fact]
    public async Task Is_safe_under_concurrent_writes_and_reads()
    {
        var log = new ActivityLog(TestClock.At(10), capacity: 100);
        var writers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                log.Record(Action("x"), ExecutionOutcome.Success);
            }
        }));
        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                _ = log.Recent();
                _ = log.Today();
            }
        });
        await Task.WhenAll(writers.Append(reader));
        Assert.Equal(4000, log.Today().Succeeded);
        Assert.Equal(100, log.Recent().Count);
    }
}
