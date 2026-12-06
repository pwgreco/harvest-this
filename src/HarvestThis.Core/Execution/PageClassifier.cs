namespace HarvestThis.Core.Execution;

/// <summary>
/// Classifies a loaded page into an <see cref="ExecutionResult"/>. Shared by the HTTP and WebView2
/// executors, so both back off for the same reasons (guardrail 2).
/// </summary>
public static class PageClassifier
{
    // Phrases from challenge/CAPTCHA interstitials that some engines serve with 200/202. Kept
    // specific on purpose: a generic word like "captcha" also appears in normal result pages,
    // and a false match would back off hard from a healthy host.
    private static readonly string[] ChallengeMarkers =
    [
        "/sorry/index",
        "detected unusual traffic",
        "verify you are a human",
        "are you a robot",
        "anomaly-modal",
    ];

    /// <param name="status">HTTP status of the final response.</param>
    /// <param name="requested">The URL we asked for.</param>
    /// <param name="final">Where we ended up after redirects.</param>
    /// <param name="bodyPrefix">The start of the page text or HTML, if read (null if not).</param>
    /// <param name="retryAfter">Server-requested wait, if any.</param>
    public static ExecutionResult Classify(int status, Uri requested, Uri final, string? bodyPrefix, TimeSpan? retryAfter)
    {
        var respondingHost = string.Equals(final.Host, requested.Host, StringComparison.OrdinalIgnoreCase) ? null : final.Host;

        if (status == 403 || status == 999 || final.AbsolutePath.StartsWith("/sorry", StringComparison.OrdinalIgnoreCase))
        {
            return new ExecutionResult(ExecutionOutcome.Blocked, retryAfter, respondingHost);
        }

        if (status == 429 || status >= 500)
        {
            return new ExecutionResult(ExecutionOutcome.Throttled, retryAfter, respondingHost);
        }

        if (status < 200 || status >= 300)
        {
            return new ExecutionResult(ExecutionOutcome.Failed, retryAfter, respondingHost);
        }

        // Consent walls (consent.google.com, guce.yahoo.com) are not results pages.
        if (respondingHost is not null &&
            (respondingHost.StartsWith("consent.", StringComparison.OrdinalIgnoreCase) ||
             respondingHost.StartsWith("guce.", StringComparison.OrdinalIgnoreCase)))
        {
            return new ExecutionResult(ExecutionOutcome.Failed, null, respondingHost);
        }

        if (status == 202 || (bodyPrefix is not null && LooksLikeChallenge(bodyPrefix)))
        {
            return new ExecutionResult(ExecutionOutcome.Blocked, retryAfter, respondingHost);
        }

        return new ExecutionResult(ExecutionOutcome.Success, retryAfter, respondingHost);
    }

    public static bool LooksLikeChallenge(string body) =>
        ChallengeMarkers.Any(m => body.Contains(m, StringComparison.OrdinalIgnoreCase));
}
