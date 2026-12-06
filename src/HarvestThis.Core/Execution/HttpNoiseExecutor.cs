using System.Net;
using System.Text;

namespace HarvestThis.Core.Execution;

/// <summary>
/// Baseline executor: a browser-like GET from this machine's IP. It has weak attribution, with
/// no real browser cookies or JavaScript; the WebView2 executor in M4 replaces it for most work.
/// </summary>
public sealed class HttpNoiseExecutor(HttpClient http, BrowserIdentity identity, TimeProvider? time = null) : INoiseExecutor
{
    /// <summary>Deadline for the whole request, headers and body. HttpClient.Timeout covers only the headers.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Cap per response, to respect bandwidth (guardrail 7). Enough to classify the page.</summary>
    internal const int MaxBodyBytes = 192 * 1024;

    // Markers of challenge/CAPTCHA pages that some engines serve with 200/202.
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

    /// <summary>Creates an HttpClient suited to this executor: decompression, HTTP/2, cookies in memory, timeout.</summary>
    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = true,
        CookieContainer = new CookieContainer(),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    {
        Timeout = RequestTimeout,
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
    };

    public async Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        using var request = BuildRequest(action);
        using var deadline = new CancellationTokenSource(RequestTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var token = linked.Token;
        try
        {
            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

            var finalUri = response.RequestMessage?.RequestUri ?? action.Target;
            var respondingHost = string.Equals(finalUri.Host, action.Target.Host, StringComparison.OrdinalIgnoreCase)
                ? null
                : finalUri.Host;
            var retryAfter = RetryAfter(response);
            var status = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.Forbidden || status == 999)
            {
                return new ExecutionResult(ExecutionOutcome.Blocked, retryAfter, respondingHost);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests || status >= 500)
            {
                return new ExecutionResult(ExecutionOutcome.Throttled, retryAfter, respondingHost);
            }

            if (finalUri.AbsolutePath.StartsWith("/sorry", StringComparison.OrdinalIgnoreCase))
            {
                return new ExecutionResult(ExecutionOutcome.Blocked, retryAfter, respondingHost);
            }

            if (!response.IsSuccessStatusCode)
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

            var body = await ReadPrefixAsync(response, token).ConfigureAwait(false);
            var outcome = LooksLikeChallenge(body) || response.StatusCode == HttpStatusCode.Accepted
                ? ExecutionOutcome.Blocked
                : ExecutionOutcome.Success;
            return new ExecutionResult(outcome, retryAfter, respondingHost);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ExecutionResult(ExecutionOutcome.Throttled); // timeout: host is slow or stalled
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException)
        {
            return new ExecutionResult(ExecutionOutcome.Failed); // corrupt compressed body, unsupported scheme
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError)
        {
            return new ExecutionResult(ExecutionOutcome.Failed); // offline or DNS issue, not the host's fault
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return new ExecutionResult(ExecutionOutcome.Throttled); // connection refused/reset
        }
    }

    internal HttpRequestMessage BuildRequest(NoiseAction action)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, action.Target);
        var h = request.Headers;
        h.TryAddWithoutValidation("User-Agent", identity.UserAgent);
        h.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8");
        h.TryAddWithoutValidation("Accept-Language", identity.AcceptLanguage);
        h.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate, br");
        h.TryAddWithoutValidation("Sec-CH-UA", identity.SecChUa);
        h.TryAddWithoutValidation("Sec-CH-UA-Mobile", "?0");
        h.TryAddWithoutValidation("Sec-CH-UA-Platform", "\"Windows\"");
        h.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        h.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        h.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        h.TryAddWithoutValidation("Sec-Fetch-User", "?1");
        if (action.Referrer is { } referrer)
        {
            request.Headers.Referrer = referrer;
            var sameSite = string.Equals(referrer.Host, action.Target.Host, StringComparison.OrdinalIgnoreCase);
            h.TryAddWithoutValidation("Sec-Fetch-Site", sameSite ? "same-origin" : "cross-site");
        }
        else
        {
            h.TryAddWithoutValidation("Sec-Fetch-Site", "none"); // typed in the address bar
        }

        return request;
    }

    internal static bool LooksLikeChallenge(string body) =>
        ChallengeMarkers.Any(m => body.Contains(m, StringComparison.OrdinalIgnoreCase));

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - _time.GetUtcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static async Task<string> ReadPrefixAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[MaxBodyBytes];
        var total = 0;
        int read;
        while (total < buffer.Length &&
               (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, total);
    }
}
