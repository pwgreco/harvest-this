// Ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

using System.Globalization;

namespace HarvestThis.Core.Targeting;

/// <summary>
/// Layer 0, base popularity (ported from fauxx's <c>CategoryPopularityLayer</c>): each category's
/// share of real topical web visits, square-root damped and scaled to average 1, with a floor of
/// 0.1. Real interests are skewed, and noise drawn evenly across a taxonomy is easy to tell apart.
/// </summary>
public static class CategoryPopularity
{
    internal const double Exponent = 0.5;
    internal const double MinWeight = 0.1;

    private static readonly Lazy<IReadOnlyDictionary<Category, double>> Embedded =
        new(() => WeightsFrom(ParseShares(EmbeddedData.ReadLines("category_popularity.txt"))));

    public static IReadOnlyDictionary<Category, double> Weights => Embedded.Value;

    internal static Dictionary<Category, double> ParseShares(IEnumerable<string> lines)
    {
        var shares = new Dictionary<Category, double>();
        foreach (var line in lines)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2
                && Categories.TryParseDataName(parts[0], out var category)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var share)
                && share > 0 && double.IsFinite(share))
            {
                shares[category] = share;
            }
        }

        return shares;
    }

    /// <summary>Square-root damped, averaging 1 over the measured categories; unmeasured ones get 1.</summary>
    internal static IReadOnlyDictionary<Category, double> WeightsFrom(IReadOnlyDictionary<Category, double> shares)
    {
        if (shares.Count == 0)
        {
            return Categories.All.ToDictionary(c => c, _ => 1.0);
        }

        var raised = shares.ToDictionary(kv => kv.Key, kv => Math.Pow(kv.Value, Exponent));
        var mean = raised.Values.Average();
        return Categories.All.ToDictionary(c => c, c => raised.TryGetValue(c, out var r) ? Math.Max(r / mean, MinWeight) : 1.0);
    }
}
