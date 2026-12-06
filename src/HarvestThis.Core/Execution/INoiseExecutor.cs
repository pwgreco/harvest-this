namespace HarvestThis.Core.Execution;

public enum ExecutionOutcome
{
    /// <summary>Got real content (e.g. a results page).</summary>
    Success,

    /// <summary>The host signalled overload (429/5xx, timeout, connection drop); back off.</summary>
    Throttled,

    /// <summary>The host is refusing us (403, 999, CAPTCHA/challenge page); back off hard.</summary>
    Blocked,

    /// <summary>Anything else (4xx, DNS failure, consent wall). No backoff, no strike reset.</summary>
    Failed,
}

/// <param name="Outcome">What happened.</param>
/// <param name="RetryAfter">Server-requested wait (Retry-After header), if any.</param>
/// <param name="RespondingHost">Host that produced the final response after redirects, if different.</param>
/// <param name="FollowedPages">Further pages a browser executor opened (a result click, same-site links), each already rate-limited through <see cref="INavigationGate"/>.</param>
/// <param name="PrefetchedHosts">Hosts a browser executor hinted for DNS prefetch on the pages it loaded (module 5); looked up, never connected to.</param>
public sealed record ExecutionResult(
    ExecutionOutcome Outcome,
    TimeSpan? RetryAfter = null,
    string? RespondingHost = null,
    IReadOnlyList<Uri>? FollowedPages = null,
    IReadOnlyList<string>? PrefetchedHosts = null);

/// <summary>Performs a <see cref="NoiseAction"/>. Never decides what to do, only how.</summary>
public interface INoiseExecutor
{
    Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken);
}
