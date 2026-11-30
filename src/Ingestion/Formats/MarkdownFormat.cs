using Markdig.Syntax;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Markdown, read as CommonMark reads it, by Markdig's block parser. Every heading (ATX or setext, at
/// the top level, in a list item or in a block quote) opens a section whose address is the heading
/// path; a heading's own lines are not part of the body, so a rename changes the path hash and not the
/// body hash. A setext heading that is a paragraph and a table, as GitHub's Markdown reads one, is
/// neither. Every fenced code block, wherever it sits, is a <see cref="CodeBlock"/> whose language is
/// the first word of its info string and whose content is what CommonMark gives. Every list item, wherever it
/// sits, is a <see cref="ListItem"/>, numbered as CommonMark numbers it in a numbered list. A heading, fence or item
/// inside an HTML block, a comment or an indented code block is text. A document with no headings is one
/// section. Its title is its front matter's, or else its first level-1 heading
/// outside any list item or block quote. An opening YAML or TOML front matter block is no section: it
/// gives the document's title, status and metadata, and the sections start after it, at their places
/// in the whole text. A document is read to <see cref="CommonMarkTree.MaxLines"/> lines, and one the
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

        var outline = new MarkdownOutline(lines, first, warnings);
        if (tree != null)
            Read(tree, outline, lines, from, cancellationToken);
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
            sections = Section.Whole(normalized, from, read);
        return new StructuredDocument(front?.Title ?? outline.Title, sections, tree != null ? outline.Blocks : Array.Empty<CodeBlock>(),
            normalized, warnings)
        {
            Status = front?.Status,
            Metadata = front?.Metadata ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Lines = SourceLines.OneToOne(lines, origins),
            ListItems = outline.Items
        };
    }

    /// <summary>
    /// The tree's headings, fences and list items, in document order, into the outline, its offsets counted on from
    /// <paramref name="from"/>.
    /// </summary>
    private static void Read(MarkdownDocument tree, MarkdownOutline outline, TextLines lines, int from, CancellationToken cancellationToken)
    {
        foreach (var (block, index) in CommonMarkTree.Structure(tree, cancellationToken))
        {
            if (block is ListItemBlock item)
            {
                outline.Items.Add(ItemOf(item, index, lines, from));
            }
            else if (block is HeadingBlock heading)
            {
                if (CommonMarkTree.IsTable(heading))
                    continue;
                var top = lines.LineOf(from + heading.Span.Start);
                var bottom = lines.LineOf(from + heading.Span.End);
                if (!outline.Heading(heading.Level, CommonMarkTree.TextOf(heading), top, bottom, heading.Parent is MarkdownDocument))
                    return;
            }
            else if (block is FencedCodeBlock fence)
            {
                // The content starts on the line after the opening fence, at its start, whatever containers hold it.
                var open = lines.LineOf(from + fence.Span.Start);
                var start = lines.Start(open + 1);
                var count = fence.Lines.Count;
                var end = count == 0 ? start : Math.Max(start, lines.End(lines.LineOf(from + fence.Lines.Lines[count - 1].Position)));
                outline.Fence(fence.Info ?? "", string.Join('\n', CommonMarkTree.LinesOf(fence)), start, end, fence.ClosingFencedCharCount > 0);
            }
        }
    }

    /// <summary>
    /// The item at <paramref name="index"/> in its list: from its marker when only indentation comes before it on its line,
    /// and else from the start of that line, which a block quote's marker or an outer item's begins; to the end of its last line.
    /// </summary>
    private static ListItem ItemOf(ListItemBlock item, int index, TextLines lines, int from)
    {
        var marker = from + item.Span.Start;
        var start = lines.Start(lines.LineOf(marker));
        if (lines.Text.AsSpan(start, marker - start).IsWhiteSpace())
            start = marker;
        return new ListItem(start, lines.End(lines.LineOf(from + item.Span.End)), CommonMarkTree.DepthOf(item),
            CommonMarkTree.NumberOf(item, index));
    }
}
