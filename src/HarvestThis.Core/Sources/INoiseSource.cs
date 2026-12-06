namespace HarvestThis.Core.Sources;

/// <summary>
/// Generates decoy actions. Implementations must be pure: no I/O, no clock, and all
/// randomness taken from the supplied <see cref="Random"/> so tests are deterministic.
/// </summary>
public interface INoiseSource
{
    string Name { get; }

    NoiseAction Generate(Random random);
}
