using System.Net;
using System.Net.Sockets;
using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Execution;

/// <summary>
/// Performs DNS noise actions through the system resolver (whose logs, the ISP's and the
/// network's, are the point): the site's name, a pause while "the HTML arrives", then the hosts
/// its pages load (<see cref="PageDependencies"/>) in concurrent waves of 2–5 with short pauses
/// between, as a browser asks for them. Each dependency host passes
/// <see cref="SafetyFilter.IsAllowedHost"/> first. Only names are resolved; nothing connects.
/// Success means the site's name resolved; a name that doesn't exist is a failure, never a
/// throttle, so it can't trigger backoff. Each lookup has a timeout and a burst has a time
/// budget. The Windows DNS client cache answers repeat names itself, so popular hosts (fonts,
/// tag managers) often never reach the network; that's expected, as it is for a real browser.
/// The typical hosts include ad servers: resolving a name is not a request, so it can't count
/// as an ad impression or click. Never reuse that list for HTTP. Used from the engine thread only.
/// </summary>
public sealed class DnsNoiseExecutor : INoiseExecutor
{
    /// <summary>At most this many dependency lookups follow the site's.</summary>
    public const int MaxBurstLookups = 30;

    /// <summary>A lookup slower than this counts as unresolved, and ends the burst.</summary>
    public TimeSpan LookupTimeout { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>A burst stops once it has taken this long, so a slow resolver can't hold the engine.</summary>
    public TimeSpan BurstBudget { get; init; } = TimeSpan.FromSeconds(10);

    private readonly Func<string, CancellationToken, Task<int?>> _resolve;
    private readonly PageDependencies _dependencies;
    private readonly SafetyFilter _safety;
    private readonly Random _random;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="resolve">Looks a name up; the number of addresses, or null if it didn't resolve. Null: the system resolver.</param>
    /// <param name="delay">Waits between lookups. Null: <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public DnsNoiseExecutor(
        PageDependencies dependencies,
        SafetyFilter safety,
        Random random,
        Func<string, CancellationToken, Task<int?>>? resolve = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _dependencies = dependencies;
        _safety = safety;
        _random = random;
        _resolve = resolve ?? SystemResolveAsync;
        _delay = delay ?? Task.Delay;
    }

    public async Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        var site = action.Target.Host;
        if (!_safety.IsAllowedHost(site))
        {
            return new ExecutionResult(ExecutionOutcome.Failed);
        }

        var started = Environment.TickCount64;
        var (siteAddresses, siteTimedOut) = await LookupAsync(site, cancellationToken).ConfigureAwait(false);
        if (siteAddresses is null || siteTimedOut)
        {
            return new ExecutionResult(ExecutionOutcome.Failed);
        }

        var others = _dependencies.DependenciesOf(site, _random)
            .Where(_safety.IsAllowedHost)
            .Take(MaxBurstLookups)
            .ToList();
        // The page's own lookups come in waves, as a browser finds hosts in the HTML, then in CSS
        // and scripts, then in ad slots: a few at once (a browser resolves in parallel), with
        // pauses between. The first wave waits for the HTML to arrive.
        var next = 0;
        var gap = TimeSpan.FromMilliseconds(_random.Next(150, 601));
        while (next < others.Count)
        {
            await _delay(gap, cancellationToken).ConfigureAwait(false);
            var wave = others.Skip(next).Take(_random.Next(2, 6)).ToList();
            next += wave.Count;
            var results = await Task.WhenAll(wave.Select(h => LookupAsync(h, cancellationToken))).ConfigureAwait(false);
            if (results.Any(r => r.TimedOut) || TimeSpan.FromMilliseconds(Environment.TickCount64 - started) > BurstBudget)
            {
                break; // the resolver is struggling: don't pile on
            }

            gap = WaveGap();
        }

        return new ExecutionResult(ExecutionOutcome.Success);
    }

    /// <summary>Between waves: lognormal around 250 ms, 60 ms to 1.5 s.</summary>
    private TimeSpan WaveGap()
    {
        var u1 = 1.0 - _random.NextDouble();
        var z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * _random.NextDouble());
        return TimeSpan.FromMilliseconds(Math.Clamp(250 * Math.Exp(0.8 * z), 60, 1500));
    }

    /// <summary>One lookup with its own timeout. Any resolver error is an unresolved name; only the caller's cancellation propagates.</summary>
    private async Task<(int? Addresses, bool TimedOut)> LookupAsync(string host, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(LookupTimeout);
        try
        {
            return (await _resolve(host, timeout.Token).ConfigureAwait(false), false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, true);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException or PlatformNotSupportedException)
        {
            return (null, false); // an odd name or a resolver error: skip it, keep the burst
        }
    }

    private static async Task<int?> SystemResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            return addresses.Length;
        }
        catch (SocketException)
        {
            return null; // no such name, or the resolver is unreachable
        }
        catch (ArgumentException)
        {
            return null; // not a name the resolver accepts
        }
    }
}

/// <summary>Sends DNS noise to its own executor and everything else on to <paramref name="other"/>.</summary>
public sealed class KindRouter(INoiseExecutor dns, INoiseExecutor other) : INoiseExecutor
{
    public Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.Kind == NoiseKind.Dns
            ? dns.ExecuteAsync(action, cancellationToken)
            : other.ExecuteAsync(action, cancellationToken);
    }
}
