using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>A word of a question the index holds in no form, and the FTS5 terms the lists look for in its place.</summary>
internal sealed record MissingWord(string Word, IReadOnlyList<string> Terms);

/// <summary>
/// The FTS5 queries one search runs, written against the open index. <see cref="Keyword"/> asks for each word as written:
/// a word the index holds matches its stem alone, since a prefix of a stem would add only longer words that merely begin
/// with it (<c>organ</c> for <c>organization</c>), and a word of three or more letters it does not hold matches as a
/// prefix (<c>config</c> for <c>configuration</c>), the one way such a word can match. <see cref="Fuzzy"/> is the same
/// query with every word of the letters a to z the index does not hold replaced by its <see cref="Corrections"/>; it is
/// null when no word has a correction, as when the index holds every word. <see cref="Missing"/> are the words of three or
/// more letters it does not hold, in the question's order.
/// </summary>
internal sealed record SearchQueries(string Keyword, string? Fuzzy, IReadOnlyList<MissingWord> Missing)
{
    /// <summary>
    /// The queries for <paramref name="words"/>, each once; the fuzzy one only when <paramref name="fuzzy"/> asks for it. A
    /// word is looked up in the index once, and the vocabulary is read only when a word may need correcting.
    /// </summary>
    public static SearchQueries For(IReadOnlyList<string> words, UnitRepository units, bool fuzzy)
    {
        var missing = words.Where(w => w.Length >= FtsQueryBuilder.MinLength && !units.AnyMatch(FtsQueryBuilder.Term(w))).ToList();
        var asWritten = words.ToDictionary(w => w, w => FtsQueryBuilder.Term(w, prefix: missing.Contains(w)), StringComparer.Ordinal);
        var correctable = fuzzy ? missing.Where(Vocabulary.IsLetters).ToList() : new List<string>();
        var vocabulary = correctable.Count == 0 ? null : units.Vocabulary();
        var corrected = correctable.Select(w => (Word: w, Terms: Corrections.For(w, vocabulary!).Select(c => FtsQueryBuilder.Term(c)).ToArray()))
            .Where(c => c.Terms.Length > 0).ToDictionary(c => c.Word, c => c.Terms, StringComparer.Ordinal);
        return new SearchQueries(
            FtsQueryBuilder.AnyOf(words.Select(w => asWritten[w])),
            corrected.Count == 0 ? null
                : FtsQueryBuilder.AnyOf(words.SelectMany(w => corrected.GetValueOrDefault(w, new[] { asWritten[w] })).Distinct(StringComparer.Ordinal)),
            missing.Select(w => new MissingWord(w, corrected.GetValueOrDefault(w, Array.Empty<string>()).Prepend(asWritten[w]).ToList())).ToList());
    }
}

/// <summary>
/// The corpus words a word the index does not hold was likely meant as. The index holds stems, so the word's stem is
/// compared with the vocabulary's: within one edit for a stem of three to five letters and two for a longer one, and none
/// for a shorter one, which is near too many. The closest come first, then the most widely held, then in ordinal order; at
/// most <see cref="PerWord"/>, never a function word, each written as a word the index's tokenizer turns into that stem.
/// </summary>
internal static class Corrections
{
    /// <summary>The most corrections one word is replaced by.</summary>
    public const int PerWord = 3;

    /// <summary>
    /// How many edits from <paramref name="word"/>, as it is compared, what it was meant as may be; none from one too short to
    /// tell.
    /// </summary>
    public static int MaxEdits(string word) => word.Length < FtsQueryBuilder.MinLength ? 0 : word.Length <= 5 ? 1 : 2;

    /// <summary>The corrections of a word of at least three letters a to z, best first; none for any other word.</summary>
    public static IReadOnlyList<string> For(string word, Vocabulary vocabulary)
    {
        if (!Vocabulary.IsLetters(word))
            return Array.Empty<string>();
        var stem = PorterStemmer.Stem(word);
        return vocabulary.Near(stem, MaxEdits(stem)).Found
            .Where(n => n.Edits > 0 && !FtsQueryBuilder.IsFunctionWord(n.Word))
            .OrderBy(n => n.Edits).ThenByDescending(n => n.Documents).ThenBy(n => n.Word, StringComparer.Ordinal)
            .Select(n => PorterStemmer.WordFor(n.Word))
            .OfType<string>()
            .Take(PerWord)
            .ToList();
    }
}
