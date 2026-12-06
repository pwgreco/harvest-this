// Ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>
/// Layer 3, persona rotation (fauxx's <c>PersonaRotationLayer</c>). Keeps one persona until its
/// lifetime ends, then generates the next. A persona's interests get weight 1.79 and everything
/// else 0.345: fauxx's 85% persona-following blend of 2.0 / 0.3 with a 0.6 baseline.
/// Thread-safe; time and randomness are injected.
/// </summary>
public sealed class PersonaRotation
{
    internal const double AlignedWeight = (2.0 * 0.85) + (0.6 * 0.15);
    internal const double MisalignedWeight = (0.3 * 0.85) + (0.6 * 0.15);

    private readonly PersonaGenerator _generator;
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly Lock _lock = new();
    private Persona _current;

    /// <param name="restored">A persona saved earlier; used if it hasn't expired, so a restart doesn't rotate.</param>
    public PersonaRotation(PersonaGenerator generator, TimeProvider time, Random random, Persona? restored = null)
    {
        _generator = generator;
        _time = time;
        _random = random;
        var now = time.GetUtcNow();
        _current = restored is not null && restored.ActiveUntil > now
            ? restored
            : generator.Generate(now, random, restored);
    }

    /// <summary>
    /// Raised (on the calling thread, outside the lock) after a new persona takes over. Events from
    /// two threads can arrive out of order, so a handler that saves state should save
    /// <see cref="Current"/>, not its argument. Handler exceptions are swallowed so they can't break
    /// session generation.
    /// </summary>
    public event Action<Persona>? Rotated;

    /// <summary>The live persona, rotating first if the current one has expired.</summary>
    public Persona Current
    {
        get
        {
            Persona? rotated = null;
            Persona current;
            lock (_lock)
            {
                var now = _time.GetUtcNow();
                if (now >= _current.ActiveUntil)
                {
                    _current = _generator.Generate(now, _random, _current);
                    rotated = _current;
                }

                current = _current;
            }

            if (rotated is not null)
            {
                Announce(rotated);
            }

            return current;
        }
    }

    /// <summary>Replaces the persona now (a user-requested rotation).</summary>
    public Persona RotateNow()
    {
        Persona next;
        lock (_lock)
        {
            _current = _generator.Generate(_time.GetUtcNow(), _random, _current);
            next = _current;
        }

        Announce(next);
        return next;
    }

    private void Announce(Persona persona)
    {
        foreach (var handler in Rotated?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<Persona>)handler)(persona);
            }
#pragma warning disable CA1031 // A subscriber's failure must not break decoy generation.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    public static IReadOnlyDictionary<Category, double> WeightsFor(Persona persona) =>
        Categories.All.ToDictionary(c => c, c => persona.Interests.Contains(c) ? AlignedWeight : MisalignedWeight);
}
