namespace DocLensMcp.Application.Queries;

/// <summary>
/// The parts FTS5 queries are made of. A query's words are its runs of letters, numbers and underscores, lower-cased,
/// each once, without the function words unless nothing else remains. A word becomes a quoted term, so FTS5 operators in
/// the input are text, and terms are OR-ed, so BM25 ranks by how many match. The index stems every word it holds, and a
/// quoted term is stemmed alike, so a term matches every form of its word the stemmer folds together.
/// </summary>
internal static class FtsQueryBuilder
{
    /// <summary>The fewest letters a word needs to match as a prefix or to be corrected.</summary>
    public const int MinLength = 3;

    // Function words that would only add noise as OR-ed terms. Dropped unless the whole query consists of them.
    private static readonly HashSet<string> _stopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "at", "by", "for", "with", "from", "as", "is", "are", "be",
        "was", "were", "it", "its", "this", "that", "these", "those", "not", "no", "we", "our", "you", "your", "i", "let", "do", "does"
    };

    /// <summary>The function words as the index holds them, stemmed.</summary>
    private static readonly HashSet<string> _stopStems = new(_stopWords.Select(PorterStemmer.Stem), StringComparer.Ordinal);

    /// <summary>The words a search for <paramref name="query"/> looks for; none when the text has no words.</summary>
    public static IReadOnlyList<string> Words(string query)
    {
        // A word is a run of letters, numbers and underscores, found by a scan.
        var words = WordRuns.Of(query ?? "", underscore: true).Select(t => t.ToLowerInvariant()).Distinct().ToList();
        var content = words.Where(t => !_stopWords.Contains(t)).ToList();
        return content.Count > 0 ? content : words;
    }

    /// <summary>One word as a quoted term; with <paramref name="prefix"/>, matching every word its stem begins.</summary>
    public static string Term(string word, bool prefix = false) => prefix ? $"\"{word}\"*" : $"\"{word}\"";

    /// <summary>The terms OR-ed into one query.</summary>
    public static string AnyOf(IEnumerable<string> terms) => string.Join(" OR ", terms);

    /// <summary>Whether a stem is a function word's, which no correction may be.</summary>
    public static bool IsFunctionWord(string stem) => _stopStems.Contains(stem);
}
