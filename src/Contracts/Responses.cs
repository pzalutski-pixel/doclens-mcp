namespace DocLensMcp.Contracts;

// One record per tool answer. Property order is the wire order; a shape that differs by `detail`
// or by branch is its own record rather than one with nullable fields, so no answer carries keys
// it does not use. Strings are bounded as they are written: a [Quoted] label at 200 characters,
// anything unmarked at 2,000, and [WholeText] and [Identifier] fields not at all, since the first
// is sized where it is made and the second is bounded where it enters.

/// <summary>
/// What an answer says about a document, the same wherever it speaks of one: the status and the date the document states
/// about itself, as written, and the day its file was last saved. Each is left out when there is none to give.
/// </summary>
internal sealed record DocumentFacts(
    [property: Quoted, OmittedWhenNull] string? Status,
    [property: Quoted, OmittedWhenNull] string? Date,
    [property: OmittedWhenNull] string? Modified)
{
    public static DocumentFacts Of(SourceRow source) => new(source.Status, source.Date, Timestamps.Day(source.SignalTime));
}

// ---- map -------------------------------------------------------------------

/// <summary>Which corpus answered, and under which sync mode.</summary>
internal sealed record MapCorpus(string? Id, string Path, string Sync);

internal sealed record MapDocument(
    [property: Identifier] string Source,
    [property: Quoted] string Title,
    [property: Inlined] DocumentFacts Facts,
    // The other fields the document states about itself in its front matter. Empty when it states none.
    [property: Quoted] IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyList<MapHeading> Headings,
    IReadOnlyList<string> Warnings);

/// <summary>
/// One section of a document that has a heading: its heading path, the lines of the file it occupies from its
/// heading to its last line (null when they cannot be traced), how many pieces it is cut into, and the pieces of it
/// that are pieces of numbered list items, each with its label; omitted when none is.
/// </summary>
internal sealed record MapHeading([property: Identifier] string Heading, LineRange? Lines, int Pieces,
    [property: OmittedWhenNull] IReadOnlyList<MapItem>? Items);

/// <summary>A piece of a numbered list item: its position under its heading path, which its key carries, and its label.</summary>
internal sealed record MapItem(int Position, [property: Quoted] string Label);

internal sealed record MapDocumentConcise([property: Identifier] string Source, [property: Quoted] string Title,
    [property: Inlined] DocumentFacts Facts, int Warnings);

/// <summary>
/// One page of the corpus outline: its documents, with their headings at <c>detail=full</c>, how many documents the
/// corpus holds, whether the outline goes on past this page, exact totals, and, when the page opens inside a document
/// or stops before the outline ends, notes that say where and why.
/// </summary>
internal sealed record MapResponse(
    MapCorpus Corpus,
    string Detail,
    IReadOnlyList<object> Documents,
    int DocumentsTotal,
    bool Truncated,
    CorpusCounts Totals,
    [property: OmittedWhenNull] IReadOnlyList<string>? Notes);

// ---- search ----------------------------------------------------------------

/// <summary>
/// One piece a search found, given whole: its key for get, its document, its heading path, the label of the numbered
/// list item it is a piece of (omitted when it is none), the lines of its file it occupies (null when they cannot be
/// traced), what is known of its document, its score, the header row of the table it goes on with
/// when that table was cut before it (omitted otherwise), which says what the columns of its rows are, and its text as the
/// document holds it.
/// </summary>
internal sealed record SearchPassage([property: Identifier] string Key, [property: Identifier] string Source,
    [property: Identifier] string Heading, [property: Quoted, OmittedWhenNull] string? Label, LineRange? Lines, [property: Inlined] DocumentFacts Facts,
    double Score, [property: WholeText, OmittedWhenNull] string? TableHeader, [property: WholeText] string Text);

/// <summary>
/// One piece a search found after its passages, in one line: its key for get, its heading path, the label of the
/// numbered list item it is a piece of (omitted when it is none), the lines of its file it occupies, and its lead, the
/// first sentence of its text, or the start of that sentence when it is longer than a line, in which case
/// <paramref name="Cut"/> is true.
/// </summary>
internal sealed record SearchPointer([property: Identifier] string Key, [property: Identifier] string Heading,
    [property: Quoted, OmittedWhenNull] string? Label, LineRange? Lines, string Lead, bool Cut);

/// <summary>
/// One page of a search, in ranking order: the best pieces whole as passages, then pointers to the next ones; and, when
/// the page holds fewer passages or pieces than it could, or nothing matched, notes that say so.
/// </summary>
internal sealed record SearchResponse([property: Quoted] string Query, IReadOnlyList<SearchPassage> Passages,
    IReadOnlyList<SearchPointer> Pointers, [property: OmittedWhenNull] IReadOnlyList<string>? Notes);

// ---- get -------------------------------------------------------------------

/// <summary>
/// Why a source could not be used in the last sync: the stage it failed at ("read" or "parse"),
/// the exception's type, and its message, with the corpus's own paths reduced to source ids.
/// </summary>
internal sealed record SourceFailureView(string Stage, string Exception, string Message);

/// <summary>
/// One section of a document: its heading path, the lines of the file it occupies from its heading on, how many
/// pieces it is cut into, and the length of its text.
/// </summary>
internal sealed record DocumentSectionView([property: Identifier] string Heading, LineRange? Lines, int Pieces, int Chars);

internal sealed record GetDocumentResponse(
    [property: Identifier] string Source,
    [property: Quoted] string Title,
    // The connector's own version signal, as stored: "mtime:…;size:…" for a file.
    string Version,
    [property: Inlined] DocumentFacts Facts,
    // The other fields the document states about itself in its front matter. Empty when it states none.
    [property: Quoted] IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyList<DocumentSectionView> Sections,
    [property: WholeText] string Text,
    bool Truncated,
    // Why the last sync could not read or parse it, or null when it could. On failure, the pieces
    // are those of the last good read.
    SourceFailureView? Failure);

/// <summary>
/// One piece by its key: its document, key and heading path, the lines of the file it occupies, what is known of
/// its document, the span of it the key names, the header row of the table it goes on with when that table was cut before
/// it (omitted otherwise), its text, and the heading paths a key's heading matched when it matched more than one.
/// </summary>
internal sealed record GetPieceResponse(
    [property: Identifier] string Source,
    [property: Identifier] string Key,
    [property: Identifier] string Heading,
    LineRange? Lines,
    [property: Inlined] DocumentFacts Facts,
    string? Span,
    [property: WholeText, OmittedWhenNull] string? TableHeader,
    [property: WholeText] string Text,
    bool Truncated,
    [property: Identifier] IReadOnlyList<string>? Ambiguous);

/// <summary>
/// A range of a document's lines, read from its file as written when asked: its document, the lines the text holds
/// (from the first asked for to the last, the file's last line, or the line the text stops after, whichever comes
/// first), how many lines the file has, what is known of the document, the lines joined by line feeds, and whether the
/// text stops before the lines asked for do.
/// </summary>
internal sealed record GetLinesResponse(
    [property: Identifier] string Source,
    LineRange Lines,
    int FileLines,
    [property: Inlined] DocumentFacts Facts,
    [property: WholeText] string Text,
    bool Truncated);

/// <summary>
/// One section by its key: its document, key and heading path, the lines of the file it occupies from its
/// heading on, what is known of its document, its pieces (their keys are its key with @ and each position from
/// <paramref name="FirstPiece"/> on, one for each of <paramref name="Pieces"/>), the span of it the key
/// names, its text (its pieces joined as the document joins them), and the heading paths a key's heading
/// matched when it matched more than one section.
/// </summary>
internal sealed record GetSectionResponse(
    [property: Identifier] string Source,
    [property: Identifier] string Key,
    [property: Identifier] string Heading,
    LineRange? Lines,
    [property: Inlined] DocumentFacts Facts,
    int FirstPiece,
    int Pieces,
    string? Span,
    [property: WholeText] string Text,
    bool Truncated,
    [property: Identifier] IReadOnlyList<string>? Ambiguous);
