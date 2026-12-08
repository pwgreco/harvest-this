using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;

namespace HarvestThis.Core.Tests.Execution;

public class PageClassifierTests
{
    private static readonly Uri Req = new("https://www.bing.com/search?q=x");

    [Theory]
    [InlineData(200, ExecutionOutcome.Success)]
    [InlineData(202, ExecutionOutcome.Blocked)]
    [InlineData(403, ExecutionOutcome.Blocked)]
    [InlineData(999, ExecutionOutcome.Blocked)]
    [InlineData(429, ExecutionOutcome.Throttled)]
    [InlineData(503, ExecutionOutcome.Throttled)]
    [InlineData(404, ExecutionOutcome.Failed)]
    public void Status_codes(int status, ExecutionOutcome expected) =>
        Assert.Equal(expected, PageClassifier.Classify(status, Req, Req, "results", null).Outcome);

    [Fact]
    public void Challenge_text_on_200_is_blocked() =>
        Assert.Equal(ExecutionOutcome.Blocked, PageClassifier.Classify(200, Req, Req, "Please verify you are a human", null).Outcome);

    [Fact]
    public void Ordinary_page_mentioning_captcha_is_not_blocked() =>
        Assert.Equal(ExecutionOutcome.Success, PageClassifier.Classify(200, Req, Req, "how to solve a captcha in puzzles", null).Outcome);

    [Fact]
    public void Consent_wall_redirect_is_failed_with_responding_host()
    {
        var r = PageClassifier.Classify(200, Req, new Uri("https://consent.yahoo.com/v2"), "agree", null);
        Assert.Equal(ExecutionOutcome.Failed, r.Outcome);
        Assert.Equal("consent.yahoo.com", r.RespondingHost);
    }

    [Fact]
    public void Status_zero_is_failed() =>
        Assert.Equal(ExecutionOutcome.Failed, PageClassifier.Classify(0, Req, Req, null, null).Outcome);

    [Fact]
    public void Google_sorry_path_with_200_is_blocked() =>
        Assert.Equal(
            ExecutionOutcome.Blocked,
            PageClassifier.Classify(200, Req, new Uri("https://www.google.com/sorry/index?continue=x"), "x", null).Outcome);

    [Fact]
    public void Retry_after_passes_through() =>
        Assert.Equal(TimeSpan.FromMinutes(3), PageClassifier.Classify(429, Req, Req, null, TimeSpan.FromMinutes(3)).RetryAfter);
}

public class NavigationPolicyTests
{
    private static readonly SafetyFilter Safety = new(["casino"]);

    [Theory]
    [InlineData("https://www.example.com/article", true)]
    [InlineData("about:blank", true)]
    [InlineData("https://www.googleadservices.com/pagead/aclk?x=1", false)]
    [InlineData("https://www.google.com/aclk?sa=l", false)]
    [InlineData("https://ad.doubleclick.net/ddm/clk/1", false)]
    [InlineData("https://www.example.com/casino-bonus", false)]
    [InlineData("mailto:someone@example.com", false)]
    [InlineData("ms-windows-store://pdp/?productid=x", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("data:text/html,<script>alert(1)</script>", false)]
    [InlineData("blob:https://example.com/uuid", false)]
    [InlineData("https://casino.example.com/", false)]
    [InlineData("https://www.best-casino.example/", false)]
    public void Page_initiated_navigations(string url, bool allowed) =>
        Assert.Equal(allowed, NavigationPolicy.Allow(new Uri(url), Safety));
}

public class ExecutorRouterTests
{
    private sealed class Fake(Func<ExecutionResult> run) : INoiseExecutor
    {
        public int Calls { get; private set; }

        public Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(run());
        }
    }

    private static readonly NoiseAction Action = new(NoiseKind.Search, new Uri("https://x.example/"), "t");
    private static readonly ExecutionResult Ok = new(ExecutionOutcome.Success);

    [Fact]
    public async Task Uses_preferred_when_available()
    {
        var preferred = new Fake(() => Ok);
        var fallback = new Fake(() => Ok);
        await new ExecutorRouter(preferred, fallback, () => true).ExecuteAsync(Action, CancellationToken.None);
        Assert.Equal((1, 0), (preferred.Calls, fallback.Calls));
    }

    [Fact]
    public async Task Uses_fallback_when_preferred_unavailable()
    {
        var preferred = new Fake(() => Ok);
        var fallback = new Fake(() => Ok);
        await new ExecutorRouter(preferred, fallback, () => false).ExecuteAsync(Action, CancellationToken.None);
        Assert.Equal((0, 1), (preferred.Calls, fallback.Calls));
    }

    [Fact]
    public async Task Crash_retries_on_fallback_and_repeated_crashes_switch_for_good()
    {
        var preferred = new Fake(() => throw new InvalidOperationException("webview died"));
        var fallback = new Fake(() => Ok);
        var router = new ExecutorRouter(preferred, fallback, () => true);
        var failures = 0;
        router.PreferredFailed += _ => failures++;

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(ExecutionOutcome.Success, (await router.ExecuteAsync(Action, CancellationToken.None)).Outcome);
        }

        Assert.Equal(ExecutorRouter.MaxConsecutiveFailures, preferred.Calls);
        Assert.Equal(5, fallback.Calls);
        Assert.Equal(ExecutorRouter.MaxConsecutiveFailures, failures);
        Assert.False(router.UsingPreferred);
    }

    [Fact]
    public async Task Non_consecutive_crashes_never_trip_the_permanent_fallback()
    {
        var calls = 0;
        var preferred = new Fake(() => ++calls % 2 == 0 ? Ok : throw new InvalidOperationException("flaky"));
        var router = new ExecutorRouter(preferred, new Fake(() => Ok), () => true);
        for (var i = 0; i < 20; i++)
        {
            await router.ExecuteAsync(Action, CancellationToken.None);
        }

        Assert.True(router.UsingPreferred);
    }

    [Fact]
    public async Task Cancellation_is_not_treated_as_a_crash()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var preferred = new Fake(() => throw new OperationCanceledException(cts.Token));
        var router = new ExecutorRouter(preferred, new Fake(() => Ok), () => true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => router.ExecuteAsync(Action, cts.Token));
    }
}

public class BrowserProfilesAndIdentityTests
{
    [Theory]
    [InlineData(null, "decoy-default")]
    [InlineData("  ", "decoy-default")]
    [InlineData("p1", "decoy-p1")]
    [InlineData("a b/c", "decoy-a_b_c")]
    public void Profile_names_are_safe(string? persona, string expected) =>
        Assert.Equal(expected, BrowserProfiles.NameFor(persona));

    [Fact]
    public void Profile_names_are_capped_at_64() =>
        Assert.Equal(64, BrowserProfiles.NameFor(new string('x', 200)).Length);

    [Theory]
    [InlineData("131.0.2903.86", 131)]
    [InlineData("143.0.3650.0 canary", 143)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("garbage", null)]
    public void Major_version_parsing(string? version, int? expected) =>
        Assert.Equal(expected, BrowserIdentity.MajorFromVersionString(version));

    [Fact]
    public void Installed_edge_version_wins_over_the_estimate()
    {
        var identity = BrowserIdentity.ForHost(TestClock.At(10), System.Globalization.CultureInfo.InvariantCulture, "140.0.1.2");
        Assert.Equal(140, identity.ChromiumMajor);
    }

    [Fact]
    public void Profile_names_for_saved_personas_ignore_case()
    {
        var keep = BrowserProfiles.NamesFor(["abc", "DEF", null]);
        Assert.Contains("decoy-abc", keep);
        Assert.Contains("DECOY-def", keep);
        Assert.Contains(BrowserProfiles.Default, keep);
        Assert.Equal(3, keep.Count);
    }

    [Fact]
    public void Results_dwell_is_human_and_bounded()
    {
        var random = new Random(1);
        var dwells = Enumerable.Range(0, 5000).Select(_ => SearchQueryNoiseSource.ResultsDwell(random)).ToList();
        Assert.All(dwells, d => Assert.InRange(d, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(90)));
        Assert.InRange(dwells.Count(d => d <= TimeSpan.FromSeconds(30)) / 5000.0, 0.94, 0.98); // a few long looks
        Assert.InRange(dwells.Average(d => d.TotalSeconds), 7, 12);
    }
}
