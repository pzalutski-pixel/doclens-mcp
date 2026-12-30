using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>One page of the outline and the cursor of the page after it, null when this page is the last.</summary>
internal sealed record MapAnswer(MapResponse Response, string? NextCursor);

/// <summary>
/// The outline of the corpus: its documents with their titles, what is known of each, metadata, headings (each with
/// the lines of the file its section occupies, how many pieces it is cut into and the labels of those
/// that are pieces of numbered list items) and warnings, and exact totals; <c>detail=concise</c> drops
/// metadata and headings and counts the warnings. The outline is answered a page at a time, as
/// <see cref="MapPage"/> cuts it, paged by a cursor over its rows: each document, then each of its headings.
/// </summary>
internal sealed class CorpusMap
{
    public const int DefaultLimit = 500;

    private readonly ICorpusContextProvider _corpus;
    private readonly CorpusStatistics _statistics;
    private readonly DocLensConfig _config;

    public CorpusMap(ICorpusContextProvider corpus, CorpusStatistics statistics, DocLensConfig config)
    {
        _corpus = corpus;
        _statistics = statistics;
        _config = config;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    /// <summary>
    /// The page of the outline that starts at row <paramref name="offset"/> and lists at most <paramref name="limit"/>
    /// documents, in an answer whose envelope carries <paramref name="reasons"/>; or null when the cursor's
    /// <paramref name="digest"/> names other rows than the outline holds now, since a row would then be shown twice or
    /// never. The next page's cursor carries the digest of these rows and starts after the last row this page shows.
    /// </summary>
    public MapAnswer? Build(bool concise, int limit, int offset, string? digest, IReadOnlyList<string> reasons)
    {
        var sources = Corpus.Sources.All();
        var headings = concise
            ? Array.Empty<(string Source, string Heading, LineRange? Lines, int Pieces, int SectionOrdinal)>().ToLookup(h => h.Source)
            : Corpus.Units.Headings().ToLookup(h => h.Source, StringComparer.Ordinal);
        var items = concise
            ? new Dictionary<(string, int), MapItem[]>()
            : Corpus.Units.Labels().GroupBy(l => (l.Source, l.SectionOrdinal))
                .ToDictionary(g => g.Key, g => g.Select(l => new MapItem(l.Position, l.Label)).ToArray());
        var outline = sources.Select(src => concise
            ? new OutlineDocument(src.Id, new MapDocumentConcise(Corpus.Keys.SourceId(src.Id), src.Title, DocumentFacts.Of(src),
                SourceWarningsJson.Parse(src.Warnings).Length), Array.Empty<MapHeading>())
            : new OutlineDocument(src.Id, new MapDocument(Corpus.Keys.SourceId(src.Id), src.Title, DocumentFacts.Of(src),
                    SourceMetadataJson.Parse(src.Metadata), Array.Empty<MapHeading>(), SourceWarningsJson.Parse(src.Warnings)),
                headings[src.Id].Select(h => new MapHeading(h.Heading, h.Lines, h.Pieces, items.GetValueOrDefault((h.Source, h.SectionOrdinal))))
                    .ToArray())).ToList();
        // Each row as the cursor's digest names it: a document by its source id, a heading by its path after a #.
        var rows = outline.SelectMany(d => d.Headings.Select(h => "#" + h.Heading).Prepend(d.Source)).ToList();
        if (!Cursor.IsOf(digest, rows))
            return null;

        // map runs behind the sync gate, so a corpus is open and its path is set.
        var corpus = new MapCorpus(Corpus.CorpusId, Corpus.CorpusPath!.Replace('\\', '/'), _config.SyncName);
        var cut = MapPage.Cut(outline, offset, limit, MapPage.Room(corpus, reasons));
        var next = Cursor.Next(offset, cut.Rows, rows);
        var response = new MapResponse(corpus, concise ? "concise" : "full", cut.Documents, sources.Count, next != null,
            _statistics.Counts(), cut.Notes.Count == 0 ? null : cut.Notes);
        return new MapAnswer(response, next);
    }
}
