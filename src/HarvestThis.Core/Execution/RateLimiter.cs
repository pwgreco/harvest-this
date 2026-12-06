namespace HarvestThis.Core.Execution;

/// <summary>
/// Guardrail 2 (see CLAUDE.md): enforces minimum spacing globally and per host, plus backoff
/// for hosts that answer 429/5xx. Not optional: every executor call goes through it.
/// </summary>
public sealed class RateLimiter(TimeProvider time)
{
    private readonly Dictionary<string, DateTimeOffset> _hostNextAllowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _hostStrikes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private DateTimeOffset _globalNextAllowed = DateTimeOffset.MinValue;

    public TimeSpan GlobalMinSpacing { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan PerHostMinSpacing { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromHours(6);

    public bool TryAcquire(string host)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (now < _globalNextAllowed ||
                (_hostNextAllowed.TryGetValue(host, out var next) && now < next))
            {
                return false;
            }

            _globalNextAllowed = now + GlobalMinSpacing;
            _hostNextAllowed[host] = now + PerHostMinSpacing;
            return true;
        }
    }

    /// <summary>Call when a host signals overload. Backoff doubles per strike, capped at MaxBackoff.</summary>
    public void Penalize(string host)
    {
        lock (_lock)
        {
            var strikes = _hostStrikes[host] = _hostStrikes.GetValueOrDefault(host) + 1;
            var backoff = TimeSpan.FromTicks(Math.Min(
                PerHostMinSpacing.Ticks * (1L << Math.Min(strikes, 20)),
                MaxBackoff.Ticks));
            _hostNextAllowed[host] = time.GetUtcNow() + backoff;
        }
    }

    public void ReportSuccess(string host)
    {
        lock (_lock)
        {
            _hostStrikes.Remove(host);
        }
    }
}
