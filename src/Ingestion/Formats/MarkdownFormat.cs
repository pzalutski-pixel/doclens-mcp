using Markdig.Syntax;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Markdown, read as CommonMark reads it, by Markdig's block parser. Every heading (ATX or setext, at
/// the top level, in a list item or in a block quote) opens a section whose address is the heading
/// path; a heading's own lines are not part of the body, so a rename changes the path hash and not the
/// body hash. Its blocks, wherever they sit, are its list items, numbered as CommonMark numbers them in a
/// numbered list, its fenced code blocks, and its tables, as GitHub's Markdown reads them (<see cref="PipeTable"/>);
/// a setext heading that is a paragraph and a table is neither a heading nor a paragraph alone. A heading,
/// fence, item or table inside an HTML block, a comment or an indented code block is text. A document with no
/// headings is one section. Its title is its front matter's, or else its first level-1 heading
/// outside any list item or block quote. An opening YAML or TOML front matter block gives the document's title,
/// status, date and metadata, and is text of the document as it is written: a block of its own at the start of the
/// text before the first heading. A document is read to <see cref="CommonMarkTree.MaxLines"/> lines, and one the
/// parser is not given is read as text with no headings, with a warning that says why. Each line of the
/// normalized text is one line of the file, and the document says which.
/// </summary>
internal sealed class MarkdownFormat : IDocumentFormat
{
    public string ContentType => "text/markdown";

    public StructuredDocument Parse(string text, CancellationToken cancellationToken)
    {
        // The parse itself cannot be stopped, so the call's token is checked before it and as its tree is walked.
        cancellationToken.ThrowIfCancellationRequested();
        var origins = new List<int>();
        var normalized = TextNormalizer.Normalize(text, origins);
        var lines = new TextLines(normalized);
        var front = FrontMatter.Opens(text) ? FrontMatter.Read(lines) : null;
        var warnings = new List<string>(front?.Warnings ?? Array.Empty<string>());
        var first = Math.Min(front?.BodyLine ?? 0, lines.Count);
        var last = Math.Min(lines.Count, CommonMarkTree.MaxLines);
        var from = lines.Start(first);
        var to = Math.Max(from, lines.End(last - 1));
        var tree = from < to ? CommonMarkTree.Parse(lines, first, last, warnings) : null;
        cancellationToken.ThrowIfCancellationRequested();

        var outline = new MarkdownOutline(lines, warnings);
        var blocks = new List<DocumentBlock>();
        if (front is { BodyLine: > 0 })
            blocks.Add(new DocumentBlock(BlockKind.FrontMatter, 0, lines.End(first - 1)) { Title = front.TitleSpan });
        if (tree != null)
            Read(tree, outline, blocks, lines, from, cancellationToken);
        var read = tree != null ? to : normalized.Length;
        if (!outline.Capped)
        {
            outline.Flush(tree != null ? last : lines.Count);
            if (tree != null && last < lines.Count)
                warnings.Add($"the document holds more than {CommonMarkTree.MaxLines} lines; it is read to line {CommonMarkTree.MaxLines} and no further");
        }
        outline.Finish();

        var sections = outline.Sections;
        if (!outline.HasHeadings)
            sections = Section.Whole(normalized, 0, read);
        return new StructuredDocument(front?.Title ?? outline.Title, sections, normalized, warnings)
        {
            Status = front?.Status,
            Date = front?.Date,
            Metadata = front?.Metadata ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Lines = SourceLines.OneToOne(lines, origins),
            Blocks = blocks
        };
    }

    /// <summary>
    /// The tree's headings into <paramref name="outline"/>, and its list items, fences and tables into
    /// <paramref name="blocks"/>, in document order, the tree's offsets counted on from <paramref name="from"/>.
    /// </summary>
    private static void Read(MarkdownDocument tree, MarkdownOutline outline, List<DocumentBlock> blocks, TextLines lines, int from,
        CancellationToken cancellationToken)
    {
        foreach (var (block, index) in CommonMarkTree.Structure(tree, cancellationToken))
        {
            switch (block)
            {
                case ListItemBlock item:
                    blocks.Add(ItemOf(item, index, lines, from));
                    break;
                case FencedCodeBlock fence:
                    blocks.Add(CodeOf(fence, lines, from));
                    break;
                case LeafBlock leaf when PipeTable.HeaderIn(leaf) is >= 0 and var header:
                    blocks.AddRange(TableOf(leaf, header, lines, from));
                    break;
                case HeadingBlock heading:
                    var top = lines.LineOf(from + heading.Span.Start);
                    var bottom = lines.LineOf(from + heading.Span.End);
                    if (!outline.Heading(heading.Level, CommonMarkTree.TextOf(heading), top, bottom, heading.Parent is MarkdownDocument))
                        return;
                    break;
            }
        }
    }

    /// <summary>
    /// The item at <paramref name="index"/> in its list: from its marker when only indentation comes before it on its line,
    /// and else from the start of that line, which a block quote's marker or an outer item's begins; to the end of its last line.
    /// </summary>
    private static DocumentBlock ItemOf(ListItemBlock item, int index, TextLines lines, int from)
    {
        var marker = from + item.Span.Start;
        var start = lines.Start(lines.LineOf(marker));
        if (lines.Text.AsSpan(start, marker - start).IsWhiteSpace())
            start = marker;
        return new DocumentBlock(BlockKind.Item, start, lines.End(lines.LineOf(from + item.Span.End)))
        {
            Number = CommonMarkTree.NumberOf(item, index)
        };
    }

    /// <summary>The lines of a fenced code block, from its opening fence's to its closing fence's, or to its last when the document never closes it.</summary>
    private static DocumentBlock CodeOf(FencedCodeBlock fence, TextLines lines, int from)
    {
        var open = lines.LineOf(from + fence.Span.Start);
        var count = fence.Lines.Count;
        var last = count == 0 ? open + 1
            : lines.LineOf(from + fence.Lines.Lines[count - 1].Position) + (fence.ClosingFencedCharCount > 0 ? 1 : 0);
        return new DocumentBlock(BlockKind.Code, lines.Start(open), lines.End(last));
    }

    /// <summary>
    /// The table whose header row is line <paramref name="header"/> of <paramref name="block"/>, and its rows: the first is
    /// the header row with the delimiter row under it. Each starts at its text when only indentation comes before it on its
    /// line, and else at the start of the line, as an item does.
    /// </summary>
    private static IEnumerable<DocumentBlock> TableOf(LeafBlock block, int header, TextLines lines, int from)
    {
        var rows = block.Lines.Lines;
        var last = block.Lines.Count - 1;
        yield return new DocumentBlock(BlockKind.Table, Start(header), End(last)) { Header = DocumentBlock.HeaderOf(new[] { rows[header].Slice.ToString() }) };
        yield return new DocumentBlock(BlockKind.Row, Start(header), End(header + 1));
        for (var row = header + 2; row <= last; row++)
            yield return new DocumentBlock(BlockKind.Row, Start(row), End(row));

        int Line(int row) => lines.LineOf(from + rows[row].Position);

        int End(int row) => lines.End(Line(row));

        int Start(int row)
        {
            var line = lines.Span(Line(row));
            var text = line.TrimStart();
            return lines.Start(Line(row)) + (text.StartsWith(rows[row].Slice.AsSpan().TrimStart()) ? line.Length - text.Length : 0);
        }
    }
}
