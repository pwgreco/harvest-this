namespace HarvestThis.Core.Execution;

public enum ExecutionOutcome
{
    Success,

    /// <summary>The host signalled overload (429/5xx); the engine will back off.</summary>
    Throttled,
    Failed,
}

/// <summary>Performs a <see cref="NoiseAction"/>. Never decides what to do, only how.</summary>
public interface INoiseExecutor
{
    Task<ExecutionOutcome> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken);
}
