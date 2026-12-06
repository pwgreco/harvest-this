namespace HarvestThis.Core.Sources;

/// <summary>
/// Turns corpus lines into queries shaped like what people type, and makes follow-ups that
/// reformulate rather than append. The banks are public (they come from fauxx), so emitting a line
/// verbatim would let anyone match decoys with one lookup. The corpus is a seed, not the output.
/// <list type="bullet">
/// <item>Most queries are cut down to keywords: question prefix, stopwords and trailing
/// qualifiers dropped, at most 4 words ("how to make french demi glace at home" becomes
/// "make french demi glace").</item>
/// <item>Some stay as full questions, and a few get a typo.</item>
/// <item>Follow-ups add or swap a modifier, drop a word, switch between keyword and question
/// form, or (rarely) add "reddit"/"youtube".</item>
/// </list>
/// Pure: all randomness comes from the caller.
/// </summary>
internal static class QueryShaper
{
    internal const double FullQuestionShare = 0.25;
    internal const double TypoShare = 0.03;
    internal const int MaxKeywordWords = 4;

    private static readonly string[] QuestionPrefixes =
    [
        "how do i ", "how do you ", "how to ", "how much ", "how many ", "how long ", "how often ",
        "what is the ", "what is a ", "what is ", "what are the ", "what are ", "what to ", "what does ",
        "why do ", "why does ", "why is ", "when to ", "when is ", "where to ", "which is ", "is it ",
        "can you ", "should i ", "best way to ", "ways to ", "tips for ", "guide to ", "ideas for ",
    ];

    private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "to", "for", "of", "in", "on", "at", "with", "and", "or", "your", "my",
        "you", "is", "are", "do", "does", "it", "that", "this", "from", "by", "about", "i", "can",
        "be", "should", "will", "into", "their", "its", "vs.",
        "what", "how", "why", "when", "where", "which", // question words the prefixes didn't catch

    };

    // Words that pad the end of a listicle title but that people rarely type.
    private static readonly HashSet<string> TrailingQualifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "explained", "overview", "guide", "tips", "ideas", "basics", "beginners", "beginner",
        "properly", "correctly", "successfully", "effectively", "safely", "quickly", "easily",
        "home", "today", "online", "first", "time", "work", "works", "happened", "steps",
        "step", "checklist", "options", "comparison", "differences", "advice", "history",
    };

    private static readonly string[] ShoppingModifiers = ["best", "cheap", "reviews", "vs", "price", "deals", "top", "used"];

    private static readonly string[] InfoModifiers = ["meaning", "facts", "timeline", "why", "examples", "summary"];

    private static readonly string[] HowToModifiers = ["easy", "fast", "diy", "without tools", "tutorial", "video"];

    /// <summary>The query an opener becomes: usually keywords, sometimes the full question.</summary>
    public static string Shape(string line, Random random)
    {
        var query = random.NextDouble() < FullQuestionShare ? Clean(line) : Keywords(line);
        return MaybeTypo(query, random);
    }

    /// <summary>
    /// A follow-up that reformulates <paramref name="previous"/> (shaped from <paramref name="line"/>).
    /// Returns null if nothing new came out.
    /// </summary>
    public static string? Reformulate(string line, string previous, bool shopping, Random random)
    {
        var keywords = Keywords(line);
        var words = keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var roll = random.NextDouble();
        string candidate;
        if (roll < 0.40)
        {
            // Add a modifier, or swap one in if the query already has one.
            var modifiers = IsHowTo(line) ? HowToModifiers : shopping ? ShoppingModifiers : InfoModifiers;
            var modifier = modifiers[random.Next(modifiers.Length)];
            words.RemoveAll(w => modifiers.Contains(w, StringComparer.OrdinalIgnoreCase));
            var core = string.Join(' ', words.Take(MaxKeywordWords - 1));
            candidate = modifier is "best" or "cheap" or "top" or "used" or "easy" or "why"
                ? $"{modifier} {core}"
                : $"{core} {modifier}";
        }
        else if (roll < 0.65 && words.Count >= 3)
        {
            // Broaden: drop one word.
            words.RemoveAt(random.Next(words.Count));
            candidate = string.Join(' ', words);
        }
        else if (roll < 0.90)
        {
            // Switch form: keywords after a question, the question after keywords.
            var full = Clean(line);
            candidate = string.Equals(previous, full, StringComparison.OrdinalIgnoreCase) ? keywords : full;
        }
        else
        {
            candidate = $"{keywords} {(random.NextDouble() < 0.5 ? "reddit" : "youtube")}";
        }

        candidate = Collapse(candidate);
        return candidate.Length == 0 || string.Equals(candidate, previous, StringComparison.OrdinalIgnoreCase)
            ? null
            : candidate;
    }

    /// <summary>Question prefix, stopwords and trailing qualifiers removed; at most four words.</summary>
    public static string Keywords(string line)
    {
        var text = Clean(line);
        foreach (var prefix in QuestionPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..];
                break;
            }
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Stopwords.Contains(w))
            .ToList();
        while (words.Count > 2 && TrailingQualifiers.Contains(words[^1]))
        {
            words.RemoveAt(words.Count - 1);
        }

        if (words.Count == 0)
        {
            return text;
        }

        return string.Join(' ', words.Take(MaxKeywordWords));
    }

    private static bool IsHowTo(string line) => Clean(line).StartsWith("how ", StringComparison.OrdinalIgnoreCase);

    private static string Clean(string line) =>
        Collapse(line.Replace("?", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal));

    private static string Collapse(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Occasionally swap two adjacent letters in one longer word, like a fast typist.</summary>
    private static string MaybeTypo(string query, Random random)
    {
        if (random.NextDouble() >= TypoShare)
        {
            return query;
        }

        var words = query.Split(' ');
        var candidates = Enumerable.Range(0, words.Length).Where(i => words[i].Length >= 5 && words[i].All(char.IsLetter)).ToList();
        if (candidates.Count == 0)
        {
            return query;
        }

        var index = candidates[random.Next(candidates.Count)];
        var chars = words[index].ToCharArray();
        var at = 1 + random.Next(chars.Length - 2);
        (chars[at], chars[at + 1]) = (chars[at + 1], chars[at]);
        words[index] = new string(chars);
        return string.Join(' ', words);
    }
}
