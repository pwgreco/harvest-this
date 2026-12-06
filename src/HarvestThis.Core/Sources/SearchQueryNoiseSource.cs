namespace HarvestThis.Core.Sources;

/// <summary>Plausible search queries built from a curated topic list, sent to a search engine.</summary>
public sealed class SearchQueryNoiseSource : INoiseSource
{
    private static readonly string[] Templates =
    [
        "{0}",
        "best {0}",
        "{0} for beginners",
        "how does {0} work",
        "{0} reviews",
        "history of {0}",
        "{0} near me",
        "cheap {0}",
        "{0} tips",
    ];

    private readonly IReadOnlyList<string> _topics;
    private readonly IReadOnlyList<string> _engineUrlTemplates;

    /// <param name="engineUrlTemplates">URL templates with a {0} placeholder for the escaped query.</param>
    /// <param name="topics">Topics to draw from; defaults to the embedded Data/topics.txt.</param>
    public SearchQueryNoiseSource(IReadOnlyList<string> engineUrlTemplates, IReadOnlyList<string>? topics = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(engineUrlTemplates.Count);
        _engineUrlTemplates = engineUrlTemplates;
        _topics = topics ?? EmbeddedData.ReadLines("topics.txt");
        ArgumentOutOfRangeException.ThrowIfZero(_topics.Count);
    }

    public string Name => "search";

    public NoiseAction Generate(Random random)
    {
        var topic = _topics[random.Next(_topics.Count)];
        var query = string.Format(null, Templates[random.Next(Templates.Length)], topic);
        var engine = _engineUrlTemplates[random.Next(_engineUrlTemplates.Count)];
        var url = new Uri(string.Format(null, engine, Uri.EscapeDataString(query)));
        return new NoiseAction(NoiseKind.Search, url, Name, query);
    }
}
