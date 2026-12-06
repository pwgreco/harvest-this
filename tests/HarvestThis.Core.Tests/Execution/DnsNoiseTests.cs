using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;
using HarvestThis.Core.Targeting;
using static HarvestThis.Core.Tests.Sources.SearchQueryNoiseSourceTests;

namespace HarvestThis.Core.Tests.Execution;

public class DnsNoiseTests
{
    private static readonly SafetyFilter Safety = new();

    private sealed class FakeResolver(params string[] missing)
    {
        public List<string> Lookups { get; } = [];

        public Task<int?> Resolve(string host, CancellationToken _)
        {
            Lookups.Add(host);
            return Task.FromResult(missing.Contains(host) ? (int?)null : 2);
        }
    }

    [Fact]
    public async Task A_resolver_error_on_one_host_skips_it_and_keeps_the_burst()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("www.rei.com", ["a.cdn.net", "b.cdn.net", "c.cdn.net"]);
        var looked = new List<string>();
        var executor = new DnsNoiseExecutor(deps, Safety, new Random(1), (h, _) =>
        {
            looked.Add(h);
            return h == "b.cdn.net" ? throw new ArgumentException("bad name") : Task.FromResult<int?>(1);
        }, (_, _) => Task.CompletedTask);

        Assert.Equal(ExecutionOutcome.Success, (await executor.ExecuteAsync(Dns("www.rei.com"), CancellationToken.None)).Outcome);
        Assert.Equal(["www.rei.com", "a.cdn.net", "b.cdn.net", "c.cdn.net"], looked);
    }

    [Fact]
    public async Task A_hung_lookup_times_out_and_ends_the_burst()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("www.rei.com", ["slow.cdn.net", .. Enumerable.Range(0, 12).Select(i => $"h{i}.cdn.net")]);
        var looked = new List<string>();
        var executor = new DnsNoiseExecutor(deps, Safety, new Random(1), async (h, ct) =>
        {
            looked.Add(h);
            if (h == "slow.cdn.net")
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return 1;
        }, (_, _) => Task.CompletedTask)
        { LookupTimeout = TimeSpan.FromMilliseconds(50) };

        Assert.Equal(ExecutionOutcome.Success, (await executor.ExecuteAsync(Dns("www.rei.com"), CancellationToken.None)).Outcome);
        Assert.Equal("slow.cdn.net", looked[1]);
        Assert.InRange(looked.Count, 2, 1 + 5); // only the first wave went out

        var hungSite = new DnsNoiseExecutor(new PageDependencies(replayDropout: 0), Safety, new Random(1), async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        }, (_, _) => Task.CompletedTask)
        { LookupTimeout = TimeSpan.FromMilliseconds(50) };
        Assert.Equal(ExecutionOutcome.Failed, (await hungSite.ExecuteAsync(Dns("www.rei.com"), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Cancellation_stops_the_burst_and_propagates()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("www.rei.com", ["a.cdn.net", .. Enumerable.Range(0, 12).Select(i => $"h{i}.cdn.net")]);
        using var cts = new CancellationTokenSource();
        var looked = new List<string>();
        var executor = new DnsNoiseExecutor(deps, Safety, new Random(1), (h, ct) =>
        {
            looked.Add(h);
            if (h == "a.cdn.net")
            {
                cts.Cancel();
            }

            ct.ThrowIfCancellationRequested();
            return Task.FromResult<int?>(1);
        }, (_, ct) => Task.Delay(0, ct));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(Dns("www.rei.com"), cts.Token));
        Assert.InRange(looked.Count, 2, 1 + 5); // nothing after the wave that was cancelled
    }

    private static (DnsNoiseExecutor Executor, FakeResolver Resolver, List<TimeSpan> Delays) Build(PageDependencies deps, params string[] missing)
    {
        var resolver = new FakeResolver(missing);
        var delays = new List<TimeSpan>();
        var executor = new DnsNoiseExecutor(deps, Safety, new Random(1), resolver.Resolve, (d, _) =>
        {
            delays.Add(d);
            return Task.CompletedTask;
        });
        return (executor, resolver, delays);
    }

    private static NoiseAction Dns(string host) => new(NoiseKind.Dns, new Uri($"https://{host}/"), "dns");

    [Fact]
    public async Task Looks_up_the_site_then_its_learned_hosts_in_order_in_waves()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("www.rei.com", ["www.rei.com", "cdn.rei.com", "fonts.gstatic.com", "www.googletagmanager.com"]);
        var (executor, resolver, delays) = Build(deps);

        var result = await executor.ExecuteAsync(Dns("www.rei.com"), CancellationToken.None);

        Assert.Equal(ExecutionOutcome.Success, result.Outcome);
        Assert.Equal(["www.rei.com", "cdn.rei.com", "fonts.gstatic.com", "www.googletagmanager.com"], resolver.Lookups);
        Assert.InRange(delays[0].TotalMilliseconds, 150, 600); // the HTML arrives
        Assert.All(delays.Skip(1), d => Assert.InRange(d.TotalMilliseconds, 60, 1500)); // between waves
        Assert.InRange(delays.Count, 1, 2); // 3 hosts: one or two waves of 2-5
    }

    [Fact]
    public async Task Unvisited_sites_get_a_few_typical_hosts()
    {
        var (executor, resolver, _) = Build(new PageDependencies(replayDropout: 0));
        await executor.ExecuteAsync(Dns("www.seriouseats.com"), CancellationToken.None);
        Assert.Equal("www.seriouseats.com", resolver.Lookups[0]);
        var typical = resolver.Lookups.Skip(1).ToList();
        Assert.True(typical.Count >= 3);
        Assert.Equal(PageDependencies.Typical.Where(typical.Contains), typical); // fonts and CDNs first, ads last
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_fails_without_a_burst()
    {
        var (executor, resolver, _) = Build(new PageDependencies(replayDropout: 0), "gone.example.org");
        var result = await executor.ExecuteAsync(Dns("gone.example.org"), CancellationToken.None);
        Assert.Equal(ExecutionOutcome.Failed, result.Outcome);
        Assert.Equal(["gone.example.org"], resolver.Lookups);
    }

    [Fact]
    public async Task Blocked_hosts_are_never_looked_up()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("www.rei.com", ["www.webmd.com", "192.168.0.1", "cdn.rei.com", "casino-ads.net"]);
        var (executor, resolver, _) = Build(deps);
        await executor.ExecuteAsync(Dns("www.rei.com"), CancellationToken.None);
        Assert.Equal(["www.rei.com", "cdn.rei.com"], resolver.Lookups);

        var (blockedSite, siteResolver, _) = Build(new PageDependencies(replayDropout: 0));
        Assert.Equal(ExecutionOutcome.Failed, (await blockedSite.ExecuteAsync(Dns("www.healthline.com"), CancellationToken.None)).Outcome);
        Assert.Empty(siteResolver.Lookups);
    }

    [Fact]
    public async Task Bursts_are_capped()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("big.example.org", Enumerable.Range(0, 30).Select(i => $"h{i}.cdn.example.net"));
        var (executor, resolver, _) = Build(deps);
        await executor.ExecuteAsync(Dns("big.example.org"), CancellationToken.None);
        Assert.Equal(1 + DnsNoiseExecutor.MaxBurstLookups, resolver.Lookups.Count);
    }

    [Fact]
    public void Dependencies_are_capped_least_recently_used_dropped_and_exclude_the_page()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("A.example.com.", ["a.example.com", "x.cdn.net", "X.CDN.NET", "y.cdn.net"]);
        Assert.Equal(["x.cdn.net", "y.cdn.net"], deps.DependenciesOf("a.example.com", new Random(0)));

        deps.Record("empty.example.com", []);
        Assert.Equal(1, deps.Count); // nothing learned from a page with no other hosts

        deps.Record("long.example.com", Enumerable.Range(0, 60).Select(i => $"h{i}.cdn.net"));
        Assert.Equal(PageDependencies.MaxHosts, deps.DependenciesOf("long.example.com", new Random(0)).Count);

        for (var i = 0; i < PageDependencies.MaxSites; i++)
        {
            deps.Record($"s{i}.example.com", ["x.cdn.net"]);
            if (i == 10)
            {
                deps.DependenciesOf("a.example.com", new Random(0)); // touch: stays
            }
        }

        Assert.Equal(PageDependencies.MaxSites, deps.Count);
        Assert.Equal(["x.cdn.net", "y.cdn.net"], deps.DependenciesOf("a.example.com", new Random(0)));
        Assert.Contains(deps.DependenciesOf("long.example.com", new Random(0)), PageDependencies.Typical.Contains); // dropped
    }

    [Fact]
    public void Parses_resource_hosts_and_rejects_garbage()
    {
        Assert.Equal(["cdn.example.net", "fonts.gstatic.com"], PageDependencies.ParseHosts("""["CDN.example.net","fonts.gstatic.com",5,"","bad host","[::1]"]"""));
        Assert.Empty(PageDependencies.ParseHosts(null));
        Assert.Empty(PageDependencies.ParseHosts("{}"));
        Assert.Empty(PageDependencies.ParseHosts("nope"));
        Assert.Contains("getEntriesByType('resource')", PageDependencies.ResourceHostsScript, StringComparison.Ordinal);
    }

    [Fact]
    public void Source_names_curated_sites_by_targeting_weight()
    {
        var crawl = new CrawlList(Safety);
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Pets ? 1.0 : 0.0);
        var persona = new Persona("p", "t", "AGE_25_34", "ENGINEER", "US_WEST", [Category.Pets], DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);
        var source = new DnsNoiseSource(new FixedTargeting(persona, weights), crawl);
        var petHosts = crawl.For(Category.Pets).Select(u => u.Host).ToHashSet();
        var random = new Random(2);
        for (var i = 0; i < 100; i++)
        {
            var actions = source.GenerateSession(random).Actions;
            Assert.InRange(actions.Count, 2, 5);
            Assert.Equal(actions.Count, actions.Select(a => a.Target.Host).Distinct().Count());
            foreach (var action in actions)
            {
                Assert.Equal(NoiseKind.Dns, action.Kind);
                Assert.Contains(action.Target.Host, petHosts);
                Assert.Equal("/", action.Target.AbsolutePath);
                Assert.Equal("p", action.PersonaId);
                Assert.True(Safety.IsAllowed(action));
            }
        }

        Assert.Equal("dns", source.Name);
    }

    [Fact]
    public void Replays_leave_out_some_learned_hosts_at_random()
    {
        var deps = new PageDependencies();
        deps.Record("a.example.com", Enumerable.Range(0, 20).Select(i => $"h{i}.cdn.net"));
        var random = new Random(5);
        var sizes = Enumerable.Range(0, 500).Select(_ => deps.DependenciesOf("a.example.com", random).Count).ToList();
        Assert.InRange(sizes.Average(), 20 * 0.80, 20 * 0.90);
        Assert.True(sizes.Distinct().Count() > 3);
    }

    [Fact]
    public void Visits_merge_into_a_sites_set()
    {
        var deps = new PageDependencies(replayDropout: 0);
        deps.Record("a.example.com", ["x.cdn.net", "y.cdn.net"]);
        deps.Record("a.example.com", ["y.cdn.net", "z.cdn.net"]);
        Assert.Equal(["x.cdn.net", "y.cdn.net", "z.cdn.net"], deps.DependenciesOf("a.example.com", new Random(0)));
        Assert.True(deps.IsLearned("A.example.com"));
        Assert.False(deps.IsLearned("b.example.com"));
    }

    [Fact]
    public void Source_prefers_sites_with_learned_bursts_once_there_are_enough()
    {
        var crawl = new CrawlList(Safety);
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Travel ? 1.0 : 0.0);
        var travelHosts = crawl.For(Category.Travel).Select(u => u.Host).Distinct().ToList();
        var deps = new PageDependencies();
        foreach (var host in travelHosts.Take(DnsNoiseSource.LearnedThreshold))
        {
            deps.Record(host, ["x.cdn.net"]);
        }

        var source = new DnsNoiseSource(new FixedTargeting(null, weights), crawl, deps, new RecentVisits(capacity: 1));
        var random = new Random(6);
        var hosts = Enumerable.Range(0, 300).SelectMany(_ => source.GenerateSession(random).Actions).Select(a => a.Target.Host).ToList();
        var learnedShare = hosts.Count(deps.IsLearned) / (double)hosts.Count;
        Assert.True(learnedShare > 0.6, $"learned share {learnedShare}");
    }

    [Fact]
    public void Dns_sessions_skip_sites_seen_recently_by_other_sources()
    {
        var hosts = Enumerable.Range(0, 6).Select(i => $"www.petsite{i}.com").ToList();
        var crawl = new CrawlList(Safety, hosts.Select(h => $"PETS https://{h}/"));
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Pets ? 1.0 : 0.0);
        var recent = new RecentVisits();
        foreach (var host in hosts.Skip(3))
        {
            recent.Add(new Uri($"https://{host}/"));
        }

        var source = new DnsNoiseSource(new FixedTargeting(null, weights), crawl, null, recent);
        var first = source.GenerateSession(new Random(1)).Actions.Take(2).Select(a => a.Target.Host);
        Assert.All(first, h => Assert.Contains(h, hosts.Take(3)));
    }

    [Fact]
    public async Task Router_sends_dns_to_the_dns_executor_only()
    {
        var seen = new List<string>();
        var router = new KindRouter(new Recording("dns", seen), new Recording("other", seen));
        await router.ExecuteAsync(Dns("a.example.org"), CancellationToken.None);
        await router.ExecuteAsync(new NoiseAction(NoiseKind.Visit, new Uri("https://a.example.org/"), "browse"), CancellationToken.None);
        await router.ExecuteAsync(new NoiseAction(NoiseKind.Search, new Uri("https://a.example.org/"), "search"), CancellationToken.None);
        Assert.Equal(["dns", "other", "other"], seen);
    }

    private sealed class Recording(string name, List<string> seen) : INoiseExecutor
    {
        public Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
        {
            seen.Add(name);
            return Task.FromResult(new ExecutionResult(ExecutionOutcome.Success));
        }
    }
}
