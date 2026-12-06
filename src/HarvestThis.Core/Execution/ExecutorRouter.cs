namespace HarvestThis.Core.Execution;

/// <summary>
/// Sends actions to the preferred executor (WebView2) while it is available, and to the fallback
/// (HTTP) otherwise. It falls back for good after <see cref="MaxConsecutiveFailures"/> crashes of
/// the preferred executor, so a broken runtime can't stop all activity.
/// </summary>
public sealed class ExecutorRouter(INoiseExecutor preferred, INoiseExecutor fallback, Func<bool> preferredAvailable) : INoiseExecutor
{
    public const int MaxConsecutiveFailures = 3;

    private int _consecutiveFailures;

    /// <summary>Raised when the preferred executor throws; the action is then retried on the fallback.</summary>
    public event Action<Exception>? PreferredFailed;

    public bool UsingPreferred => Volatile.Read(ref _consecutiveFailures) < MaxConsecutiveFailures && preferredAvailable();

    public async Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        if (!UsingPreferred)
        {
            return await fallback.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var result = await preferred.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _consecutiveFailures, 0);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any failure in the browser host must degrade to HTTP, not stop the engine.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Interlocked.Increment(ref _consecutiveFailures);
            PreferredFailed?.Invoke(ex);
            return await fallback.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
        }
    }
}
