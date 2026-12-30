using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// One resolved key: the answer body or an error, the tools to call next, and, when the answer is not
/// all the key names, why: the key names several sections and the answer is the first, or the lines it
/// names are longer than the cap.
/// </summary>
internal sealed record ResolvedContent(object? Data, string[] NextTools, DocLensError? Error, string? Shortfall = null);

/// <summary>
/// Resolves a key to its content: a source id to the whole document; a source id with #heading path
/// to that section, its pieces joined as the document joins them; a heading path with @position to
/// that piece; a section or piece key with @start-end to that text and the span of it the key names; and
/// a source id with :first-last to those lines of its file as written. The source id is the first that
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
        SourceKey parsed;
        SourceRow? source;
        try
        {
            (parsed, source) = Read(key);
        }
        catch (ArgumentException ex)
        {
            // An id the corpus could not hold is a bad argument, not a missing source.
            return Failed(ErrorCodes.InvalidParameter, ex.Message,
                "Source ids are forward-slash paths relative to the corpus root, as listed by map.");
        }
        if (source == null)
            return Failed(ErrorCodes.SourceNotFound, $"No source '{QuotedText.Of(parsed.SourceId)}' in the corpus",
                "Source ids are forward-slash paths relative to the corpus root, as listed by map.");
        if (parsed.Lines is { } lines)
            return await LineReader.ReadAsync(_corpus.Current ?? throw new CorpusNotLoadedException(), source, lines, cap, cancellationToken);

        var units = Corpus.Units.LiveInSource(source.Id);
        if (parsed.HeadingPath == null)
            return WholeDocument(source, units, cap);
        if (parsed.Position is { } position)
        {
            if (OnePiece(source, units, parsed.HeadingPath, position, parsed, cap) is { } piece)
                return piece;
            if (HeadingMatcher.Match(units, parsed.Fragment!).Count > 0)
                return OneSection(source, units, parsed.Fragment!, parsed, cap);
            if (HeadingMatcher.Match(units, parsed.HeadingPath).Count > 0)
                return NotFound($"No piece @{position} under the heading '{QuotedText.Of(parsed.HeadingPath)}' in {QuotedText.Of(parsed.SourceId)}", units);
        }
        return OneSection(source, units, parsed.HeadingPath, parsed, cap);
    }

    /// <summary>
    /// The first reading of <paramref name="key"/> whose source id names a live document, with that document; or, when
    /// none does, the key as <see cref="SourceKey.Parse"/> reads it, whose source id the missing source is reported by. A
    /// source id written as a full path inside the corpus is read as its relative id.
    /// </summary>
    private (SourceKey Key, SourceRow? Source) Read(string key)
    {
        var keys = Corpus.Keys;
        foreach (var reading in SourceKey.Readings(key, keys.Relativize))
        {
            if (Corpus.Sources.FindLive(reading.SourceId) is { } source)
                return (reading, source);
        }
        return (SourceKey.Parse(key), null);
    }

    /// <summary>A section's text: its pieces, each after the whitespace that separated it from the one before.</summary>
    private static string Joined(IEnumerable<UnitRow> pieces) => string.Concat(pieces.Select(p => p.Joint + p.Text));

    private ResolvedContent WholeDocument(SourceRow source, IReadOnlyList<UnitRow> units, int cap)
    {
        // Reassembled the way the normalized source reads: a heading with an empty
        // body contributes its heading line alone, so blank-line runs never double up.
        var sections = units.GroupBy(u => u.SectionOrdinal).Select(g => g.ToList()).ToList();
        var whole = string.Join("\n\n", sections.Select(section =>
        {
            var path = section.First().HeadingPath;
            var body = Joined(section);
            return path.Length == 0 ? body
                : body.Length == 0 ? HeadingMatcher.HeadingLine(path)
                : $"{HeadingMatcher.HeadingLine(path)}\n\n{body}";
        }));
        var truncated = whole.Length > cap;
        var data = new GetDocumentResponse(
            Corpus.Keys.SourceId(source.Id), source.Title, source.Version, SourceDate.Of(source.SignalTime), source.Status,
            SourceMetadataJson.Parse(source.Metadata),
            sections.Select(s => new DocumentSectionView(s[0].HeadingPath, s[0].SectionLines, s.Count, Joined(s).Length)).ToList(),
            truncated ? whole[..cap] : whole, truncated, FailureOf(source));
        return new ResolvedContent(data, new[] { "search", "map" }, null);
    }

    /// <summary>The piece at <paramref name="position"/> under the heading the key names, or null when there is none.</summary>
    private ResolvedContent? OnePiece(SourceRow source, IReadOnlyList<UnitRow> units, string heading, int position, SourceKey parsed, int cap)
    {
        var matches = HeadingMatcher.Match(units, heading);
        var paths = matches.Select(m => m.HeadingPath).Distinct(StringComparer.Ordinal).ToList();
        if (paths.Count == 0 || matches.FirstOrDefault(m => m.HeadingPath == paths[0] && m.Position == position) is not { } piece)
            return null;
        // A trailing segment several heading paths share names none of them alone: the first is shown, and the answer says so.
        var ambiguity = paths.Count > 1
            ? $"the heading '{QuotedText.Of(heading)}' names {paths.Count} heading paths of {Corpus.Keys.SourceId(source.Id)}; the piece under the first of them is shown"
            : null;
        var (text, truncated) = Excerpt(piece.Text, parsed.SpanStart, parsed.SpanEnd, cap);
        var data = new GetPieceResponse(
            Corpus.Keys.SourceId(source.Id), Corpus.Keys.PieceKey(source.Id, piece.HeadingPath, piece.Position), piece.HeadingPath,
            piece.Lines, SourceDate.Of(source.SignalTime), SpanOf(piece.Text, parsed), piece.TableHeader, text, truncated,
            paths.Count > 1 ? paths : null);
        return new ResolvedContent(data, new[] { "search", "get" }, null, ambiguity);
    }

    private ResolvedContent OneSection(SourceRow source, IReadOnlyList<UnitRow> units, string heading, SourceKey parsed, int cap)
    {
        var matches = HeadingMatcher.Match(units, heading);
        if (matches.Count == 0)
            return NotFound($"No heading '{QuotedText.Of(heading)}' in {QuotedText.Of(parsed.SourceId)}", units);
        // A path several sections share (two headed alike, or a trailing segment of two paths) names none of
        // them alone: the first is shown, each path is listed once, and the answer says so.
        var sections = matches.GroupBy(m => m.SectionOrdinal).Select(g => g.ToList()).ToList();
        var section = sections[0];
        var ambiguity = sections.Count > 1
            ? $"the heading '{QuotedText.Of(heading)}' names {sections.Count} sections of {Corpus.Keys.SourceId(source.Id)}; the first of them is shown"
            : null;
        var joined = Joined(section);
        var (text, truncated) = Excerpt(joined, parsed.SpanStart, parsed.SpanEnd, cap);
        var path = section[0].HeadingPath;
        var data = new GetSectionResponse(
            Corpus.Keys.SourceId(source.Id), Corpus.Keys.SectionKey(source.Id, path), path, section[0].SectionLines,
            SourceDate.Of(source.SignalTime), section[0].Position, section.Count, SpanOf(joined, parsed), text, truncated,
            sections.Count > 1 ? matches.Select(m => m.HeadingPath).Distinct(StringComparer.Ordinal).ToArray() : null);
        return new ResolvedContent(data, new[] { "search", "get" }, null, ambiguity);
    }

    private ResolvedContent NotFound(string message, IReadOnlyList<UnitRow> units) =>
        new(null, Array.Empty<string>(), new DocLensError
        {
            Code = ErrorCodes.UnitNotFound,
            Message = message,
            Context = HeadingsContext.Of(HeadingMatcher.HeadingsOf(units), _maxResults)
        });

    /// <summary>The characters the key's span names in <paramref name="text"/>, or null when it names none or reaches past the end.</summary>
    private static string? SpanOf(string text, SourceKey parsed) =>
        parsed.SpanStart != null && parsed.SpanEnd != null && parsed.SpanEnd <= text.Length && parsed.SpanStart <= parsed.SpanEnd
            ? text[parsed.SpanStart.Value..parsed.SpanEnd.Value] : null;

    /// <summary>Why the last sync could not read or parse the source, or null when it could.</summary>
    private static SourceFailureView? FailureOf(SourceRow source)
    {
        if (source.Failure == null)
            return null;
        var (stage, exception, message) = SourceFailure.Read(source.Failure);
        return new SourceFailureView(stage, exception, message);
    }

    // Whole text if it fits; otherwise a window around the span (or the head).
    private static (string Text, bool Truncated) Excerpt(string text, int? spanStart, int? spanEnd, int cap)
    {
        if (text.Length <= cap)
            return (text, false);
        var center = spanStart != null && spanEnd != null ? (spanStart.Value + spanEnd.Value) / 2 : 0;
        var start = Math.Max(0, Math.Min(center - cap / 2, text.Length - cap));
        return (text.Substring(start, cap), true);
    }

    private static ResolvedContent Failed(string code, string message, string hint) =>
        new(null, Array.Empty<string>(), new DocLensError { Code = code, Message = message, Hint = hint });
}
