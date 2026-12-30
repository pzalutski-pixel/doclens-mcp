using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// One resolved key: the answer body or an error, the tools to call next, and what the answer leaves out of what the key
/// names, one reason each: the other sections when the key names several, and the rest of a text longer than the cap; with
/// the id of the document it comes from, empty for an error.
/// </summary>
internal sealed record ResolvedContent(object? Data, string[] NextTools, DocLensError? Error, IReadOnlyList<string> LeftOut, string Source)
{
    public static ResolvedContent Failed(DocLensError error) => new(null, Array.Empty<string>(), error, Array.Empty<string>(), "");
}

/// <summary>
/// Resolves a key to its content: a source id to the whole document; a source id with #heading path
/// to that section and the sections under its heading, as the document has them; a heading path with @position to
/// that piece; and a source id with :first-last to those lines of its file as written. The source id is the first that
/// names a document of the key's readings, so a path may hold a # as a heading may: a line key that names
/// no document is read whole as a source id, since a file's name may itself end in a colon and a number,
/// and then the key is cut at each #, the longest source id first. A key whose position names no piece
/// under its heading is read whole as a heading path, since a heading may itself end in @ and a number.
/// </summary>
internal sealed class ContentResolver
{
    public const int DefaultMaxChars = 20_000;

    private readonly ICorpusContextProvider _corpus;
    private readonly int _maxResults;

    public ContentResolver(ICorpusContextProvider corpus, int maxResults)
    {
        _corpus = corpus;
        _maxResults = maxResults;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    public async Task<ResolvedContent> ResolveAsync(string key, int cap, CancellationToken cancellationToken)
    {
        const string Ids = "Source ids are forward-slash paths relative to the corpus root, as listed by map.";
        if (KeyedSource.Find(key, Corpus) is not var (parsed, source))
        {
            try
            {
                var missing = SourceKey.Parse(key).SourceId;
                return Failed(ErrorCodes.SourceNotFound, $"No source '{QuotedText.Of(missing)}' in the corpus", Ids,
                    ClosestIds.To(missing, Corpus.Sources.Ids(), Corpus.Keys));
            }
            catch (ArgumentException ex)
            {
                // An id the corpus could not hold is a bad argument, not a missing source.
                return Failed(ErrorCodes.InvalidParameter, ex.Message, Ids);
            }
        }
        if (parsed.Lines is { } lines)
            return await LineReader.ReadAsync(_corpus.Current ?? throw new CorpusNotLoadedException(), source, lines, cap, cancellationToken);

        var sections = DocumentSection.Of(Corpus.Units.InSource(source.Id));
        if (parsed.HeadingPath == null)
            return WholeDocument(source, sections, cap);
        if (parsed.Position is { } position)
        {
            if (OnePiece(source, sections, parsed.HeadingPath, position, cap) is { } piece)
                return piece;
            if (HeadingMatcher.Match(sections, parsed.Fragment!).Count > 0)
                return OneSection(source, sections, parsed.Fragment!, parsed, cap);
            if (HeadingMatcher.Match(sections, parsed.HeadingPath).Count > 0)
            {
                return NotFound($"No piece @{position} under the heading '{QuotedText.Of(parsed.HeadingPath)}' in "
                    + QuotedText.Of(parsed.SourceId), sections);
            }
        }
        return OneSection(source, sections, parsed.HeadingPath, parsed, cap);
    }

    private ResolvedContent WholeDocument(SourceRow source, IReadOnlyList<DocumentSection> sections, int cap)
    {
        var id = Corpus.Keys.SourceId(source.Id);
        var cut = CitedText.Of(sections, headed: true).Cut(cap, id, source.Lines);
        var data = new GetDocumentResponse(id, source.Title, source.Version, DocumentFacts.Of(source),
            SourceMetadataJson.Parse(source.Metadata),
            sections.Select(s => new DocumentSectionView(s.Path, s.Lines, s.Pieces.Count, s.Chars)).ToList(),
            cut.Text, cut.Shortfall != null, FailureOf(source));
        return new ResolvedContent(data, new[] { "search", "map" }, null, LeftOut(null, cut), source.Id);
    }

    /// <summary>The piece at <paramref name="position"/> under the heading the key names, or null when there is none.</summary>
    private ResolvedContent? OnePiece(SourceRow source, IReadOnlyList<DocumentSection> sections, string heading, int position, int cap)
    {
        var matches = HeadingMatcher.Match(sections, heading);
        var paths = matches.Select(s => s.Path).Distinct(StringComparer.Ordinal).ToList();
        if (matches.Where(s => s.Path == paths[0]).SelectMany(s => s.Pieces).FirstOrDefault(p => p.Position == position) is not { } piece)
            return null;
        // A trailing segment several heading paths share names none of them alone: the first is shown, and the answer says so.
        var id = Corpus.Keys.SourceId(source.Id);
        var ambiguity = paths.Count > 1
            ? $"the heading '{QuotedText.Of(heading)}' names {paths.Count} heading paths of {id}; the piece under the first of them is shown"
            : null;
        var text = CitedText.Of(piece);
        var cut = text.Cut(cap, id, text.End(source.Lines));
        var data = new GetPieceResponse(id, Corpus.Keys.PieceKey(source.Id, piece.HeadingPath, piece.Position), piece.HeadingPath,
            Given(piece.Lines, cut), DocumentFacts.Of(source), piece.TableHeader, cut.Text, cut.Shortfall != null, paths.Count > 1 ? paths : null);
        return new ResolvedContent(data, new[] { "search", "get" }, null, LeftOut(ambiguity, cut), source.Id);
    }

    private ResolvedContent OneSection(SourceRow source, IReadOnlyList<DocumentSection> sections, string heading, SourceKey parsed, int cap)
    {
        var matches = HeadingMatcher.Match(sections, heading);
        if (matches.Count == 0)
            return NotFound($"No heading '{QuotedText.Of(heading)}' in {QuotedText.Of(parsed.SourceId)}", sections);
        // A path several sections share (two headed alike, or a trailing segment of two paths) names none of them alone: the
        // first is shown, and unless the others lie under it the answer lists each path once and says so.
        var (id, section) = (Corpus.Keys.SourceId(source.Id), matches[0]);
        var shown = section.WithSubsections(sections);
        var ambiguity = matches.Except(shown).Any()
            ? $"the heading '{QuotedText.Of(heading)}' names {matches.Count} sections of {id}; the first of them is shown"
            : null;
        var text = CitedText.Of(shown, headed: false);
        var cut = text.Cut(cap, id, text.End(source.Lines));
        var lines = section.Lines is { } own && shown[^1].Lines is { } end ? new LineRange(own.First, end.Last) : null;
        var data = new GetSectionResponse(id, Corpus.Keys.SectionKey(source.Id, section.Path), section.Path, Given(lines, cut),
            DocumentFacts.Of(source), section.Pieces[0].Position, section.Pieces.Count, cut.Text, cut.Shortfall != null,
            ambiguity == null ? null : HeadingMatcher.PathsOf(matches));
        return new ResolvedContent(data, new[] { "search", "get" }, null, LeftOut(ambiguity, cut), source.Id);
    }

    /// <summary>
    /// The lines an answer gives of the <paramref name="lines"/> its key names: all of them, or, of a text that was cut, those
    /// it reaches.
    /// </summary>
    private static LineRange? Given(LineRange? lines, TextCut cut) =>
        cut.Through is { } through && lines != null ? lines with { Last = through } : lines;

    private static List<string> LeftOut(string? ambiguity, TextCut cut) => new[] { ambiguity, cut.Shortfall }.OfType<string>().ToList();

    private ResolvedContent NotFound(string message, IReadOnlyList<DocumentSection> sections) => ResolvedContent.Failed(new DocLensError
    {
        Code = ErrorCodes.UnitNotFound,
        Message = message,
        Context = HeadingsContext.Of(HeadingMatcher.PathsOf(sections), _maxResults)
    });

    /// <summary>Why the last sync could not read or parse the source, or null when it could.</summary>
    private static SourceFailureView? FailureOf(SourceRow source)
    {
        if (source.Failure == null)
            return null;
        var (stage, exception, message) = SourceFailure.Read(source.Failure);
        return new SourceFailureView(stage, exception, message);
    }

    private static ResolvedContent Failed(string code, string message, string hint, ClosestContext? closest = null) =>
        ResolvedContent.Failed(new DocLensError { Code = code, Message = message, Hint = hint, Context = closest });
}
