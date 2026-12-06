namespace HarvestThis.Core.Sources;

/// <summary>
/// Generates decoy activity as sessions: a short burst of actions on one topic, like a person
/// searching and then refining. Implementations must be pure: no I/O, no clock, and all
/// randomness taken from the supplied <see cref="Random"/> so tests are deterministic.
/// </summary>
public interface INoiseSource
{
    string Name { get; }

    /// <summary>Relative share of sessions this source gets among the enabled ones.</summary>
    double Weight => 1.0;

    NoiseSession GenerateSession(Random random);
}

/// <summary>One topic-focused burst of actions, executed in order.</summary>
public sealed record NoiseSession(string Topic, IReadOnlyList<NoiseAction> Actions);
