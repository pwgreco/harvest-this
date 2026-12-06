namespace HarvestThis.Core;

public enum NoiseKind
{
    Search,
    Visit,
}

/// <summary>One decoy action. Immutable; produced by an <see cref="Sources.INoiseSource"/>.</summary>
/// <param name="Referrer">Page this action navigates from, e.g. the previous results page for a refinement.</param>
public sealed record NoiseAction(NoiseKind Kind, Uri Target, string SourceName, string? Query = null, Uri? Referrer = null);
