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
                Announce(Rotated, rotated);
            }

            return current;
        }
    }

    /// <summary>
    /// Raised (on the calling thread, outside the lock, before <see cref="Rotated"/>) with the persona a
    /// user-requested change replaced, its <see cref="Persona.ActiveUntil"/> cut to now so it reads as
    /// retired. Save it unless its id is <see cref="Current"/>'s (events can arrive out of order).
    /// </summary>
    public event Action<Persona>? Retired;

    /// <summary>Replaces the persona now with a newly generated one (a user-requested rotation).</summary>
    public Persona RotateNow() => Replace(current => _generator.Generate(_time.GetUtcNow(), _random, current))!;

    /// <summary>
    /// Makes a saved persona the live one again, with a fresh lifetime (<see cref="PersonaGenerator.Renew"/>).
    /// Does nothing if it is already the live persona. Returns the live persona.
    /// </summary>
    public Persona SwitchTo(Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        return Replace(current => current.Id == persona.Id ? null : PersonaGenerator.Renew(persona, _time.GetUtcNow(), _random))
            ?? Current;
    }

    /// <summary>Swaps in <paramref name="next"/>'s persona under the lock; null from it means no change.</summary>
    private Persona? Replace(Func<Persona, Persona?> next)
    {
        Persona retired;
        Persona current;
        lock (_lock)
        {
            if (next(_current) is not { } replacement)
            {
                return null;
            }

            var now = _time.GetUtcNow();
            retired = _current.ActiveUntil > now ? _current with { ActiveUntil = now } : _current;
            _current = replacement;
            current = _current;
        }

        Announce(Retired, retired);
        Announce(Rotated, current);
        return current;
    }

    /// <summary>
    /// The persona that was live last among saved ones: the latest <see cref="Persona.ActiveUntil"/>,
    /// since a replaced persona's lifetime is cut to the moment it was replaced. Null if none.
    /// </summary>
    public static Persona? LastActive(IEnumerable<Persona> saved) => saved.MaxBy(p => p.ActiveUntil);

    /// <summary>
    /// Personas to offer in the switch menu: <paramref name="current"/> first, then the other saved
    /// ones, most recently live first. Duplicate ids are dropped.
    /// </summary>
    public static IReadOnlyList<Persona> Choices(Persona current, IEnumerable<Persona> saved) =>
        [current, .. saved.Where(p => p.Id != current.Id).OrderByDescending(p => p.ActiveUntil).DistinctBy(p => p.Id)];

    private static void Announce(Action<Persona>? handlers, Persona persona)
    {
        foreach (var handler in handlers?.GetInvocationList() ?? [])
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
