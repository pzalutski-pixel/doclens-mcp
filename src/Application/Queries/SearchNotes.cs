using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// What a page of a search says beside its pieces, each a sentence of what the search knows: that its ranking moved, and
/// how far the question's own words are in the documents. A document holds a word when it holds any form of it the index
/// reads as the same.
/// </summary>
internal static class SearchNotes
{
    /// <summary>The most words of a question one note names.</summary>
    public const int MostWords = 5;

    /// <summary>
    /// What a page says when the ranking moved since the page before though no document's text changed, which leaves out
    /// the <paramref name="shown"/> pieces the pages before showed.
    /// </summary>
    public static string Moved(int shown) =>
        "the ranking moved since the page before, as pieces gained vectors or the reranker ran differently, though no document's "
        + "text changed; this page goes on from the ranking as it is now, leaving out "
        + (shown == 1 ? "the piece the page before showed" : Invariant($"the {shown} pieces the pages before showed"))
        + ", so none shows twice";

    /// <summary>
    /// What a page says that found nothing: no piece holds any word of the question, when <paramref name="told"/>, or, with
    /// <paramref name="spelling"/> searched too, a word near one.
    /// </summary>
    public static string Nothing(bool told, bool spelling) => "nothing matches the query"
        + (told ? ": no piece holds any of its words" + (spelling ? ", or a word near one of them" : "") : "");

    /// <summary>What a page says whose pieces were found by meaning alone, since no piece holds any word searched for.</summary>
    public const string OnlyByMeaning =
        "no document holds any of the words searched for: these passages are only the nearest in meaning, and may be unrelated";

    /// <summary>
    /// The words of the question no document holds, each with the words the search read it as, as <paramref name="written"/>
    /// finds a term in the documents; null when there is none to name. Common words are not named, nor words the index
    /// cannot tell are missing.
    /// </summary>
    public static string? Missing(IReadOnlyList<MissingWord> missing, Func<string, string?> written)
    {
        var telling = missing.Where(m => !FtsQueryBuilder.IsCommon(m.Word) && FtsQueryBuilder.CanBeMissed(m.Word)).ToList();
        if (telling.Count == 0)
            return null;
        var named = telling.Take(MostWords).Select(m =>
        {
            var read = m.Terms.Select(written).OfType<string>().Distinct(StringComparer.Ordinal).Select(Quoted).ToList();
            return Quoted(m.Word) + (read.Count == 0 ? "" : $" (read as {Either(read)})");
        }).ToList();
        if (telling.Count > MostWords)
            named.Add(Invariant($"{telling.Count - MostWords} more of the question's words"));
        return $"no document holds the word {Either(named)}";
    }

    private static string Quoted(string word) => $"'{QuotedText.Of(word)}'";

    /// <summary><c>a</c>, <c>a or b</c>, <c>a, b or c</c>.</summary>
    private static string Either(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} or {names[^1]}";
}
