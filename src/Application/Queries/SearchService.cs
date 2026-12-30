using System.Globalization;
using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// What one search returned, with the numbers the answer contract needs, and what limited its ranking for the answer to
/// state: no embedder for its vector list, a question the model could not embed, or a reranker that ran out of time or failed.
/// </summary>
internal sealed record SearchOutcome(SearchResponse Response, int Total, int Returned, string? NextCursor, IReadOnlyList<string> Problems);

/// <summary>
/// Search over the corpus's pieces: ranked lists merged by weighted reciprocal rank fusion, best first, the first of them
/// reranked when a reranker is on, paged by a <see cref="SearchCursor"/> that marks the pieces shown, so a page goes on
/// from the ranking as it is now without showing a piece twice, each page answered as <see cref="SearchPage"/>
/// makes it: the best pieces whole, each with the lists that ranked it, then pointers to the next ones; a page that matched
/// nothing says so. The lists are <see cref="Words"/>, FTS5 BM25 over the words as written, a match in each column weighted by
/// <see cref="KeywordWeights"/>; <see cref="Spelling"/>, the same with each word the index does not hold replaced by the
/// corpus words nearest it, empty when no word needed replacing; and <see cref="Meaning"/>, the <see cref="VectorList"/>,
/// the pieces nearest the question by the embedding model's vectors, empty when there are none. Each list carries its
/// weight in <see cref="SearchWeights"/>, and a list of weight 0 is not run. Ranking is not enumeration, so the answer is
/// always best_effort.
/// </summary>
internal sealed class SearchService
{
    /// <summary>The names of the lists, by which a passage says what found it.</summary>
    public const string Words = "words", Spelling = "spelling", Meaning = "meaning";

    /// <summary>How many pieces the fuzzy list ranks.</summary>
    public const int FuzzyDepth = 50;

    private readonly ICorpusContextProvider _corpus;
    private readonly SearchWeights _weights;
    private readonly KeywordWeights _columns;
    private readonly VectorList _vectors;
    private readonly SearchRerank _reranking;

    public SearchService(ICorpusContextProvider corpus, SearchWeights weights, KeywordWeights columns, VectorList vectors,
        SearchRerank reranking)
    {
        _corpus = corpus;
        _weights = weights;
        _columns = columns;
        _vectors = vectors;
        _reranking = reranking;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    /// <summary>
    /// How deep a search ranks: 100 pieces, or the page size when that is more, whatever page is
    /// asked, so every page of a search is a page of one ranking.
    /// </summary>
    public static int Depth(int pageSize) => Math.Max(100, pageSize);

    /// <summary>
    /// One page of a search for <paramref name="words"/>, the words of <paramref name="query"/>, in an answer whose
    /// envelope carries <paramref name="reasons"/> and the outcome's problems: the pieces of the ranking the search makes
    /// now that the pages before, which <paramref name="cursor"/> marks, did not show. When the ranking moved since the
    /// page before while the corpus's text did not, the page says so; null when both moved. The next page's cursor marks
    /// the pieces this page shows as well.
    /// </summary>
    public async Task<SearchOutcome?> RunAsync(string query, IReadOnlyList<string> words, int pageSize, SearchCursor? cursor,
        IReadOnlyList<string> reasons, CancellationToken cancellationToken)
    {
        var corpus = Corpus;
        // Taken before the ranking, so a write made while it is ranked counts as a change at the next page.
        var text = SearchCursor.TextOf(corpus.CorpusId, corpus.Meta.TextVersion);
        var depth = Depth(pageSize);
        var asked = query.Trim();
        var problems = new List<string>();
        var queries = SearchQueries.For(words, corpus.Units, fuzzy: _weights.Fuzzy > 0);
        var lists = new List<RankedList<UnitHit>>();
        if (_weights.Keyword > 0)
            lists.Add(new RankedList<UnitHit>(Words, _weights.Keyword, corpus.Units.KeywordSearch(queries.Keyword, depth, _columns.Weights)));
        if (queries.Fuzzy != null)
            lists.Add(new RankedList<UnitHit>(Spelling, _weights.Fuzzy, corpus.Units.KeywordSearch(queries.Fuzzy, FuzzyDepth, _columns.Weights)));
        if (_weights.Vector > 0)
        {
            var vector = await _vectors.RankAsync(asked, cancellationToken);
            lists.Add(new RankedList<UnitHit>(Meaning, _weights.Vector, vector.Hits));
            if (vector.Problem != null)
                problems.Add(vector.Problem);
        }
        var reranked = await _reranking.OrderAsync(asked, RankFusion.Merge(lists, h => h.Id, depth), cancellationToken);
        if (reranked.Problem != null)
            problems.Add(reranked.Problem);
        var hits = reranked.Ranked;

        string KeyOf(Fused<UnitHit> hit) => corpus.Keys.PieceKey(hit.Item.SourceId, hit.Item.HeadingPath, hit.Item.Position);
        var ranking = hits.Select(KeyOf).ToList();
        var moved = cursor != null && !Cursor.IsOf(cursor.Ranking, ranking);
        if (moved && cursor!.Text != text)
            return null;
        var offset = cursor?.Offset ?? 0;
        var rest = cursor == null ? hits : hits.Where(h => !cursor.Shows(KeyOf(h))).ToList();
        // The documents are read before the texts, so a piece whose text is still there has its document's row.
        var documents = corpus.Sources.ById(rest.Take(pageSize).Select(h => h.Item.SourceId).Distinct(StringComparer.Ordinal).ToList());
        var texts = corpus.Units.Texts(rest.Take(pageSize).Select(h => h.Item.Id).ToList());
        // A piece another server deleted since the lists were made has no text and is no answer.
        var page = rest.Take(pageSize).Where(h => texts.ContainsKey(h.Item.Id)).ToList();
        var entries = page
            .Select(h => new SearchPassage(KeyOf(h), h.Item.Label, h.Item.TableHeader, h.Item.Lines,
                DocumentFacts.Of(documents[h.Item.SourceId]), h.Found, texts[h.Item.Id]))
            .ToList();
        var lead = moved ? new[] { Moved(offset) } : Array.Empty<string>();
        // The page's own note on a moved ranking is sized as a reason is, and the cursor as it would be were every entry shown.
        var cut = SearchPage.Cut(entries,
            SearchPage.Room(asked, reasons.Concat(problems).Concat(lead), SearchCursor.MostCharacters(offset + page.Count)));
        var returned = cut.Passages.Count + cut.Pointers.Count;
        var notes = hits.Count == 0 ? new[] { NothingMatches() } : lead.Concat(cut.Notes).ToArray();
        var next = returned < rest.Count ? SearchCursor.Next(cursor, page.Take(returned).Select(KeyOf).ToList(), ranking, text) : null;
        return new SearchOutcome(new SearchResponse(asked, cut.Passages, cut.Pointers, notes.Length == 0 ? null : notes), offset + rest.Count,
            returned, next, problems);
    }

    /// <summary>
    /// What a page says when the ranking moved since the page before though no document's text changed, which leaves out
    /// the <paramref name="shown"/> pieces the pages before showed.
    /// </summary>
    private static string Moved(int shown) =>
        "the ranking moved since the page before, as pieces gained vectors or the reranker ran differently, though no document's "
        + "text changed; this page goes on from the ranking as it is now, leaving out "
        + (shown == 1 ? "the piece the page before showed" : $"the {shown.ToString(CultureInfo.InvariantCulture)} pieces the pages before showed")
        + ", so none shows twice";

    /// <summary>What an answer that found nothing says: no piece holds any of its words, or, with fuzzy search on, a word near one.</summary>
    private string NothingMatches() => _weights.Fuzzy > 0
        ? "nothing matches the query: no piece holds any of its words, or a word near one of them"
        : "nothing matches the query: no piece holds any of its words";
}
