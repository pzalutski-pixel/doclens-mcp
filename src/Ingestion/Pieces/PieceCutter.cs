namespace DocLensMcp.Ingestion;

/// <summary>
/// Cuts a document into pieces, every document the same way whatever its format: each section on its own
/// (<see cref="PieceCascade"/>), so no piece crosses a heading, and a section with no text is one empty
/// piece, so its heading stays addressable. A piece's position counts the pieces under its heading path in
/// document order, on across the sections that share a path, so no two pieces of a document have one key.
/// Each piece carries the lines of the file it and its section occupy, from the document's
/// <see cref="StructuredDocument.Lines"/>, when it is a piece of a numbered list item, that item's label
/// (<see cref="ItemLabels"/>), and, when it goes on with a table cut before it, that table's header. Pieces are
/// sized by a <see cref="PieceSizing"/>: in a model's tokens, each section's within the room its title, heading
/// path and table header leave in the model's window, or in approximate tokens.
/// </summary>
internal sealed class PieceCutter
{
    /// <summary>
    /// The most tokens a piece holds: inside the range retrieval is commonly
    /// tuned in, and inside the window of every embedding model a piece may be read by.
    /// </summary>
    public const int DefaultMaxTokens = 400;

    private readonly PieceSizing _sizing;

    public PieceCutter(PieceSizing sizing)
    {
        _sizing = sizing;
    }

    /// <summary>
    /// The pieces of <paramref name="document"/>, whose title is <paramref name="title"/>, in document order, checking the
    /// call's token section by section and, within a section, before every count of its tokens.
    /// </summary>
    public List<Piece> Cut(StructuredDocument document, string title, CancellationToken cancellationToken)
    {
        var text = document.NormalizedText;
        var blocks = BlockTree.Of(document.Blocks);
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var pieces = new List<Piece>();
        for (var ordinal = 0; ordinal < document.Sections.Count; ordinal++)
        {
            if (ordinal % Section.ReadsPerCheck == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var section = document.Sections[ordinal];
            var sectionLines = document.Lines?.Of(section.HeadingStart >= 0 ? section.HeadingStart : section.CharStart, section.CharEnd);
            var spans = PieceCascade.Cut(text, section.CharStart, section.CharEnd, blocks, _sizing.Counter,
                tableHeader => _sizing.LimitFor(title, section.HeadingPath, tableHeader), cancellationToken);
            if (spans.Count == 0)
                spans.Add(new PieceSpan(section.CharStart, section.CharStart, null));
            var previous = -1;
            foreach (var (start, end, tableHeader) in spans)
            {
                var position = positions.GetValueOrDefault(section.HeadingPath) + 1;
                positions[section.HeadingPath] = position;
                var joint = previous < 0 ? "" : text[previous..start];
                pieces.Add(new Piece(section.HeadingPath, text[start..end],
                    new UnitPlace(pieces.Count, ordinal, position, joint, start, end, document.Lines?.Of(start, end),
                        document.Lines?.MapOf(start, end), section.Heading, sectionLines, ItemLabels.Of(text, blocks, start, end), tableHeader)));
                previous = end;
            }
        }
        return pieces;
    }
}
