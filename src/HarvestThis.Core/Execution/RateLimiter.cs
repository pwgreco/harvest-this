namespace HarvestThis.Core.Execution;

/// <summary>
/// Guardrail 2 (see CLAUDE.md). Enforces minimum spacing globally and per host, a per-host
/// hourly cap, and exponential backoff for hosts that throttle or block us. It always honors a
/// server's Retry-After. Not optional: every executor call goes through it.
/// </summary>
public sealed class RateLimiter(TimeProvider time) : INavigationGate
{
    private readonly Dictionary<string, DateTimeOffset> _hostNextAllowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _hostStrikes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<DateTimeOffset>> _hostRecent = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private DateTimeOffset _globalNextAllowed = DateTimeOffset.MinValue;

    public TimeSpan GlobalMinSpacing { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Minimum gap between requests to one host. fauxx uses 5 s, but its traffic spreads over many
    /// content sites. Ours is concentrated on a few search engines, so we use more.
    /// </summary>
    public TimeSpan PerHostMinSpacing { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Most requests to one host in any rolling hour.</summary>
    public int PerHostHourlyCap { get; init; } = 60;

    /// <summary>Backoff after the first overload signal from a host. Doubles with each further strike.</summary>
    public TimeSpan BaseBackoff { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Backoff after the first block (403, CAPTCHA). Doubles with each further strike.</summary>
    public TimeSpan BaseBlockBackoff { get; init; } = TimeSpan.FromMinutes(30);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromHours(6);

    public bool TryAcquire(string host)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (NextAllowedLocked(host, now) > now)
            {
                return false;
            }

            _globalNextAllowed = now + GlobalMinSpacing;
            _hostNextAllowed[host] = now + PerHostMinSpacing;
            RecentLocked(host, now).Enqueue(now);
            return true;
        }
    }

    /// <summary>How long until <see cref="TryAcquire"/> could succeed for this host (zero if now).</summary>
    public TimeSpan TimeUntilAllowed(string host)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var next = NextAllowedLocked(host, now);
            return next > now ? next - now : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Call when a host throttles (<paramref name="blocked"/> = false) or blocks us. The backoff
    /// doubles per strike up to <see cref="MaxBackoff"/>, and is never shorter than <paramref name="retryAfter"/>.
    /// </summary>
    public void Penalize(string host, TimeSpan? retryAfter = null, bool blocked = false)
    {
        lock (_lock)
        {
            var strikes = _hostStrikes[host] = _hostStrikes.GetValueOrDefault(host) + 1;
            var backoff = Doubled(blocked ? BaseBlockBackoff : BaseBackoff, strikes - 1);
            if (retryAfter is { } ra && ra > backoff)
            {
                backoff = ra < TimeSpan.FromDays(1) ? ra : TimeSpan.FromDays(1);
            }

            var until = time.GetUtcNow() + backoff;
            if (!_hostNextAllowed.TryGetValue(host, out var current) || until > current)
            {
                _hostNextAllowed[host] = until;
            }
        }
    }

    /// <inheritdoc/>
    public void Report(string host, ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        switch (result.Outcome)
        {
            case ExecutionOutcome.Throttled:
                Penalize(host, result.RetryAfter, blocked: false);
                break;
            case ExecutionOutcome.Blocked:
                Penalize(host, result.RetryAfter, blocked: true);
                break;
            case ExecutionOutcome.Success:
                ReportSuccess(host);
                break;
        }
    }

    public void ReportSuccess(string host)
    {
        lock (_lock)
        {
            _hostStrikes.Remove(host);
        }
    }

    private TimeSpan Doubled(TimeSpan baseValue, int doublings)
    {
        // Compare before multiplying so no setting can overflow.
        if (doublings >= 62 || baseValue.Ticks > MaxBackoff.Ticks >> doublings)
        {
            return MaxBackoff;
        }

        return TimeSpan.FromTicks(baseValue.Ticks << doublings);
    }

    private DateTimeOffset NextAllowedLocked(string host, DateTimeOffset now)
    {
        var next = _globalNextAllowed;
        if (_hostNextAllowed.TryGetValue(host, out var hostNext) && hostNext > next)
        {
            next = hostNext;
        }

        var recent = RecentLocked(host, now);
        if (recent.Count >= PerHostHourlyCap && recent.Count > 0)
        {
            var capFrees = recent.Peek() + TimeSpan.FromHours(1);
            if (capFrees > next)
            {
                next = capFrees;
            }
        }

        return next;
    }

    private Queue<DateTimeOffset> RecentLocked(string host, DateTimeOffset now)
    {
        if (!_hostRecent.TryGetValue(host, out var recent))
        {
            recent = _hostRecent[host] = new Queue<DateTimeOffset>();
        }

        while (recent.Count > 0 && now - recent.Peek() >= TimeSpan.FromHours(1))
        {
            recent.Dequeue();
        }

        return recent;
    }
}
