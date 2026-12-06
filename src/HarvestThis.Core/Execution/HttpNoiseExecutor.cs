using System.Net;

namespace HarvestThis.Core.Execution;

/// <summary>
/// Baseline executor: a plain GET from this machine's IP. Weak attribution (no browser
/// cookies). See docs/ROADMAP.md open question 1.
/// </summary>
public sealed class HttpNoiseExecutor(HttpClient http) : INoiseExecutor
{
    private const int MaxBodyBytes = 512 * 1024;

    public async Task<ExecutionOutcome> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http
                .GetAsync(action.Target, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                return ExecutionOutcome.Throttled;
            }

            // Read (and discard) part of the body so the request looks like a normal page load.
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            var total = 0;
            int read;
            while (total < MaxBodyBytes &&
                   (read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
            }

            return response.IsSuccessStatusCode ? ExecutionOutcome.Success : ExecutionOutcome.Failed;
        }
        catch (HttpRequestException)
        {
            return ExecutionOutcome.Failed;
        }
    }
}
