// Modelled on fauxx's QueryBankManager (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

using System.Globalization;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

/// <summary>
/// Search queries per category, ported from fauxx's English query banks
/// (<c>Data/queries/&lt;category&gt;.txt</c>). Each bank is filtered through
/// <see cref="SafetyFilter"/> when first loaded, like fauxx's <c>QueryBankManager</c>, even though
/// the shipped files are already filtered, so a list change can't sneak a blocked query in.
/// </summary>
public sealed class QueryBank
{
    public const string YearToken = "$YEAR$";

    private readonly SafetyFilter _safety;
    private readonly IReadOnlyDictionary<Category, IReadOnlyList<string>>? _supplied;
    private readonly Dictionary<Category, IReadOnlyList<string>> _loaded = [];
    private readonly Lock _lock = new();

    /// <param name="banks">Queries per category. Null: the embedded banks.</param>
    public QueryBank(SafetyFilter safety, IReadOnlyDictionary<Category, IReadOnlyList<string>>? banks = null)
    {
        _safety = safety;
        _supplied = banks;
    }

    /// <summary>The safe queries for a category, with <see cref="YearToken"/> still unresolved.</summary>
    public IReadOnlyList<string> For(Category category)
    {
        lock (_lock)
        {
            if (!_loaded.TryGetValue(category, out var queries))
            {
                var raw = _supplied is null
                    ? EmbeddedData.ReadLines($"queries.{category.DataName().ToLowerInvariant()}.txt")
                    : _supplied.GetValueOrDefault(category, []);
                queries = raw.Where(q => _safety.IsAllowedText(Resolve(q, 2000))).ToList();
                _loaded[category] = queries;
            }

            return queries;
        }
    }

    public static string Resolve(string query, int year) =>
        query.Replace(YearToken, year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
