using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// The FTS5 queries one search runs, written against the open index. <see cref="Keyword"/> asks for each word as written:
/// a word the index holds matches its stem alone, since a prefix of a stem would add only longer words that merely begin
/// with it (<c>organ</c> for <c>organization</c>), and a word of three or more letters it does not hold matches as a
/// prefix (<c>config</c> for <c>configuration</c>), the one way such a word can match. <see cref="Fuzzy"/> is the same
/// query with every word of the letters a to z the index does not hold replaced by its <see cref="Corrections"/>; it is
/// null when no word has a correction, as when the index holds every word.
/// </summary>
internal sealed record SearchQueries(string Keyword, string? Fuzzy)
{
    /// <summary>
    /// The queries for <paramref name="words"/>; the fuzzy one only when <paramref name="fuzzy"/> asks for it. A word is
    /// looked up in the index once, and the vocabulary is read only when a word may need correcting.
    /// </summary>
    public static SearchQueries For(IReadOnlyList<string> words, UnitRepository units, bool fuzzy)
    {
        var missing = words
            .Where(w => w.Length >= FtsQueryBuilder.MinLength && !units.AnyMatch(FtsQueryBuilder.Term(w)))
            .ToHashSet(StringComparer.Ordinal);
        var asWritten = words.Select(w => FtsQueryBuilder.Term(w, prefix: missing.Contains(w))).ToList();
        var keyword = FtsQueryBuilder.AnyOf(asWritten);

        var correctable = fuzzy ? words.Where(w => missing.Contains(w) && Vocabulary.IsLetters(w)).ToList() : new List<string>();
        if (correctable.Count == 0)
            return new SearchQueries(keyword, null);
        var vocabulary = units.Vocabulary();
        var corrected = correctable.ToDictionary(w => w, w => Corrections.For(w, vocabulary), StringComparer.Ordinal);
        if (corrected.Values.All(c => c.Count == 0))
            return new SearchQueries(keyword, null);
        var terms = words.SelectMany((w, i) => corrected.TryGetValue(w, out var c) && c.Count > 0
            ? c.Select(word => FtsQueryBuilder.Term(word))
            : new[] { asWritten[i] });
        return new SearchQueries(keyword, FtsQueryBuilder.AnyOf(terms.Distinct(StringComparer.Ordinal)));
    }
}

/// <summary>
/// The corpus words a word the index does not hold was likely meant as. The index holds stems, so the word's stem is
/// compared with the vocabulary's: within one edit for a word of three to five letters and two for a longer one, as
/// typed. The closest come first, then the most widely held, then in ordinal order; at most <see cref="PerWord"/>, never a
/// function word, each written as a word the index's tokenizer turns into that stem.
/// </summary>
internal static class Corrections
{
    /// <summary>The most corrections one word is replaced by.</summary>
    public const int PerWord = 3;

    /// <summary>How many edits away a correction of <paramref name="word"/> may be.</summary>
    public static int MaxEdits(string word) => word.Length <= 5 ? 1 : 2;

    /// <summary>The corrections of a word of at least three letters a to z, best first; none for any other word.</summary>
    public static IReadOnlyList<string> For(string word, Vocabulary vocabulary)
    {
        if (word.Length < FtsQueryBuilder.MinLength || !Vocabulary.IsLetters(word))
            return Array.Empty<string>();
        return vocabulary.Near(PorterStemmer.Stem(word), MaxEdits(word)).Found
            .Where(n => n.Edits > 0 && !FtsQueryBuilder.IsFunctionWord(n.Word))
            .OrderBy(n => n.Edits).ThenByDescending(n => n.Documents).ThenBy(n => n.Word, StringComparer.Ordinal)
            .Select(n => PorterStemmer.WordFor(n.Word))
            .OfType<string>()
            .Take(PerWord)
            .ToList();
    }
}
