namespace HarvestThis.Core;

public enum NoiseKind
{
    Search,
    Visit,
}

/// <summary>One decoy action. Immutable; produced by an <see cref="Sources.INoiseSource"/>.</summary>
/// <param name="Referrer">Page this action navigates from, e.g. the previous results page for a refinement.</param>
/// <param name="Dwell">How long a browser executor stays on the page after it loads, as a person reading would.</param>
/// <param name="PersonaId">Whose isolated browser profile to use (null: the default decoy profile).</param>
public sealed record NoiseAction(
    NoiseKind Kind,
    Uri Target,
    string SourceName,
    string? Query = null,
    Uri? Referrer = null,
    TimeSpan? Dwell = null,
    string? PersonaId = null);
