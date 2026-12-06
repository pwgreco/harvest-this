namespace HarvestThis.Core;

public enum NoiseKind
{
    Search,
    Visit,
}

/// <summary>One decoy action. Immutable; produced by an <see cref="Sources.INoiseSource"/>.</summary>
public sealed record NoiseAction(NoiseKind Kind, Uri Target, string SourceName, string? Query = null);
