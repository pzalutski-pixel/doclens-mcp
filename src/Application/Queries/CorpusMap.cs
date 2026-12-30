using DocLensMcp.Contracts;
using DocLensMcp.Storage;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// One answer of map, with the numbers the answer contract needs: how many folders or documents its level has, how many of
/// them it lists, and the cursor of the page after it, null when this page is the last.
/// </summary>
internal sealed record MapAnswer(MapResponse Response, int Total, int Returned, string? NextCursor);

/// <summary>
/// The overview of the corpus, or of the part of it under a path, at the deepest of three levels that fits one page:
/// <see cref="Headings"/>, every document with its headings; <see cref="Documents"/>, every document; and
/// <see cref="Folders"/>, the folders they lie in, opened as deep as fits. A level asked for is answered whatever its size,
/// a page at a time, and so is the last there is under the path when nothing fits: folders, documents where there is no
/// folder to open, headings for a document alone. Only a document's own map gives the labels of its pieces that are
/// numbered list items and the other fields of its front matter. Headings are read only once the documents are known to fit.
/// </summary>
internal sealed class CorpusMap
{
    /// <summary>The levels, by the names <c>detail</c> takes and the answer gives, deepest first.</summary>
    public const string Headings = "headings", Documents = "documents", Folders = "folders";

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

    /// <summary>A level's lines, how many there would be with every folder open, and a note on how to see more than it tells, or null.</summary>
    private sealed record Level(string Name, IReadOnlyList<MapLine> Lines, int Total, string? More);

    /// <summary>
    /// The map of <paramref name="scope"/> at the level <paramref name="detail"/> names, or at the deepest that fits when it
    /// is null: the page that starts at row <paramref name="offset"/>, in an answer whose envelope carries
    /// <paramref name="reasons"/>; or null when the cursor's <paramref name="digest"/> names other rows than this map has,
    /// since a row would then be shown twice or never.
    /// </summary>
    public MapAnswer? Build(Scope scope, string? detail, int offset, string? digest, IReadOnlyList<string> reasons)
    {
        // map runs behind the sync gate, so a corpus is open and its path is set.
        var corpus = new MapCorpus(Corpus.CorpusId, Corpus.CorpusPath!.Replace('\\', '/'), _config.SyncName,
            _statistics.Counts(Scope.Corpus));
        var room = MapPage.Room(corpus, reasons);
        var level = LevelOf(scope, detail, room);
        var rows = MapPage.Rows(level.Lines).ToList();
        if (!Cursor.IsOf(digest, rows))
            return null;
        var cut = MapPage.Cut(level.Lines, offset, room);
        var notes = level.More == null ? cut.Notes : cut.Notes.Append(level.More).ToList();
        var response = new MapResponse(corpus, level.Name,
            level.Name == Folders ? cut.Entries.Cast<MapFolder>().ToList() : null,
            level.Name == Folders ? null : cut.Entries.Cast<MapDocument>().ToList(),
            _statistics.Counts(scope), notes.Count == 0 ? null : notes);
        return new MapAnswer(response, level.Total, cut.Entries.Count, Cursor.Next(offset, cut.Rows, rows));
    }

    private Level LevelOf(Scope scope, string? detail, int room)
    {
        var sources = Corpus.Sources.All(scope);
        var pieces = Corpus.Units.CountsBySource(scope);
        if (sources is [var only] && only.Id == scope.Path)
            return new Level(Headings, new[] { OwnMap(only, pieces) }, 1, null);

        var documents = sources.Select(s => new MapLine(s.Id, Entry(s, pieces))).ToList();
        if (detail == Headings || (detail == null && MapPage.Fits(documents, room)))
        {
            var headings = Corpus.Units.Headings(scope)
                .ToLookup(h => h.Source, h => new MapHeading(h.Heading, h.Lines, h.Pieces, null), StringComparer.Ordinal);
            var headed = documents.Select(d => d with { Headings = headings[d.Key].ToList() }).ToList();
            if (detail == Headings || MapPage.Fits(headed, room))
                return new Level(Headings, headed, headed.Count, null);
            detail = Documents;
        }
        var tree = detail == Documents ? null : FolderTree.Of(scope.Path, sources, pieces);
        if (tree is not { Count: > 1 })
        {
            return new Level(Documents, documents, documents.Count,
                "headings are not listed: pass a folder or document as path to see it deeper, or detail=headings to page through them all");
        }
        var folders = tree.Opened(room, f => MapPage.Size(Entry(f))).Select(f => new MapLine(f.Path, Entry(f))).ToList();
        var closed = tree.Count - folders.Count;
        return new Level(Folders, folders, tree.Count,
            (closed == 0 ? "documents are" : Invariant($"documents, and {closed} folders deeper down, are"))
            + " not listed: pass a folder as path to see inside it, or detail=documents to page through every document");
    }

    /// <summary>One document's own map: its headings with the labels of its numbered items, and its front matter's other fields.</summary>
    private MapLine OwnMap(SourceRow source, IReadOnlyDictionary<string, int> pieces)
    {
        var items = Corpus.Units.Labels(source.Id).ToLookup(l => l.SectionOrdinal, l => new MapItem(l.Position, l.Label));
        var headings = Corpus.Units.Headings(new Scope(source.Id)).Select(h => new MapHeading(h.Heading, h.Lines, h.Pieces,
            items.Contains(h.SectionOrdinal) ? items[h.SectionOrdinal].ToList() : null));
        return new MapLine(source.Id, Entry(source, pieces) with { Metadata = SourceMetadataJson.Parse(source.Metadata) }, headings.ToList());
    }

    private MapDocument Entry(SourceRow source, IReadOnlyDictionary<string, int> pieces)
    {
        var warnings = SourceWarningsJson.Parse(source.Warnings);
        return new MapDocument(Corpus.Keys.SourceId(source.Id), source.Title, DocumentFacts.Of(source), source.Lines,
            pieces.GetValueOrDefault(source.Id), Metadata: null, warnings.Length == 0 ? null : warnings, Headings: null);
    }

    /// <summary>A folder as the answer gives it; the corpus's own is <c>.</c>, which a path argument takes for the whole corpus.</summary>
    private MapFolder Entry(FolderTree folder) => new(Corpus.Keys.SourceId(folder.Path.Length == 0 ? "." : folder.Path),
        folder.Documents, folder.Folders.Count == 0 ? null : folder.Direct, folder.Pieces, Timestamps.Day(folder.Saved));
}
