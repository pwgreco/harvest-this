namespace HarvestThis.Core.Targeting;

/// <summary>
/// How a persona browses, fixed for its lifetime and derived from its id (no state to store):
/// how often it opens a search result, how often it reads only one page of a site, how long it
/// lingers, and how loyal it is to a few favourite sites. Different personas get different habits,
/// so the decoy stream doesn't share one fingerprintable shape (as in fauxx's SearchHabits).
/// </summary>
/// <param name="ClickChance">Chance a search session ends by opening a result.</param>
/// <param name="SinglePageShare">Share of site visits that read only the landing page.</param>
/// <param name="DwellScale">Multiplies typical reading times.</param>
/// <param name="FavoriteShare">Share of visits in an interest category that go to one of its favourite sites.</param>
/// <param name="FavoriteCount">How many favourite sites it has.</param>
public sealed record PersonaHabits(double ClickChance, double SinglePageShare, double DwellScale, double FavoriteShare, int FavoriteCount)
{
    /// <summary>The habits used without a persona: the middle of every range.</summary>
    public static readonly PersonaHabits Default = new(0.70, 0.40, 1.0, 0.45, 10);

    public static PersonaHabits For(Persona? persona)
    {
        if (persona is null)
        {
            return Default;
        }

        var random = new Random(StableHash.Of("habits|" + persona.Id));
        return new PersonaHabits(
            ClickChance: 0.55 + (0.30 * random.NextDouble()),
            SinglePageShare: 0.25 + (0.30 * random.NextDouble()),
            DwellScale: 0.75 + (0.55 * random.NextDouble()),
            FavoriteShare: 0.30 + (0.30 * random.NextDouble()),
            FavoriteCount: random.Next(5, 16));
    }
}
