using System.Text;
using DocLensMcp.Ingestion.Text;

namespace DocLensMcp.Ingestion;

/// <summary>
/// HTML, as a connector offers it, read as the HTML standard's parsing algorithm reads it:
/// <c>h1</c>–<c>h6</c> address sections exactly as ATX headings
/// do, a <c>pre</c> becomes one code block in the first language a <c>code</c> element in it, or else
/// the pre itself, names, an <c>li</c> outside a heading or pre is a <see cref="ListItem"/> from the line its bullet or
/// number is laid on, what the algorithm reads as text (a textarea's content, a title's, a comment) is
/// never structure, and every other element is the text inside it (<see cref="HtmlBlocks"/>). The
/// parse (<see cref="HtmlTree"/>) is bounded and never throws on content, so a malformed page has
/// whatever structure the algorithm reads, and one it is not given is read as text with no headings.
/// Each line of the text laid out from the blocks holds text from the file's lines the blocks were
/// traced to; a page not parsed is its own text, line for line.
/// </summary>
internal sealed class HtmlFormat : IDocumentFormat
{
    public string ContentType => "text/html";

    /// <summary>
    /// The page's bytes as text, by the rule every format reads by, with the charset the page names in
    /// its own <c>&lt;meta&gt;</c> as the encoding it declares.
    /// </summary>
    public DecodedText Decode(ReadOnlyMemory<byte> content) =>
        DocumentText.Decode(content.Span, HtmlCharset.Named(content.Span));

    public StructuredDocument Parse(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var origins = new List<int>();
        var normalized = TextNormalizer.Normalize(text, origins);
        var warnings = new List<string>();
        var read = HtmlTree.Read(normalized, origins, warnings, cancellationToken);
        if (read == null)
            return new StructuredDocument(null, Section.Whole(normalized, 0, normalized.Length), Array.Empty<CodeBlock>(), normalized, warnings)
            {
                Lines = SourceLines.OneToOne(new TextLines(normalized), origins)
            };
        return Laid(read, warnings, cancellationToken);
    }

    /// <summary>
    /// The blocks laid out as the document's text: each separated from the last by a blank line, a code block fenced; and
    /// the list items placed in that text.
    /// </summary>
    private static StructuredDocument Laid(HtmlContent walked, List<string> warnings, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        // Per line of the laid-out text, the first and last line of the file it holds text from.
        var first = new List<int>();
        var last = new List<int>();
        var sections = new List<Section>();
        var codeBlocks = new List<CodeBlock>();
        var stack = new List<(int Level, string Title)>();
        var refusals = 0;
        var path = "";
        var bodyStart = 0;
        var headingStart = -1;
        string? title = null;
        var hasHeadings = false;

        void Line((int First, int Last) source)
        {
            first.Add(source.First);
            last.Add(source.Last);
        }

        int Append(string block, IEnumerable<(int First, int Last)> lines)
        {
            if (sb.Length > 0)
            {
                sb.Append("\n\n");
                Line((SourceLines.None, SourceLines.None));
            }
            var at = sb.Length;
            sb.Append(block);
            foreach (var line in lines)
                Line(line);
            return at;
        }

        void FlushSection()
        {
            var raw = sb.ToString(bodyStart, sb.Length - bodyStart);
            var leading = raw.Length - raw.TrimStart('\n').Length;
            var body = raw.Trim('\n');
            if (body.Length == 0 && path.Length == 0)
                return;   // an empty preamble is not a section
            var start = Math.Min(bodyStart + leading, sb.Length);
            sections.Add(new Section(path, body, start, start + body.Length) { HeadingStart = headingStart });
        }

        var placer = new HtmlItemPlacer(walked.Items);
        var capped = false;
        for (var index = 0; index < walked.Blocks.Count; index++)
        {
            var block = walked.Blocks[index];
            // The call's token is checked as the blocks are read, and a page is read to at most MaxSections sections.
            if (index % Section.ReadsPerCheck == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (sections.Count >= Section.MaxSections)
            {
                warnings.Add(Section.Capped($"at character {sections[^1].CharEnd}"));
                capped = true;
                break;
            }
            var origins = new List<int>();
            var content = TextNormalizer.Normalize(block.Text, origins);
            var lines = origins.Select(o => block.Lines[o]).ToList();
            int at;
            var contentAt = -1;
            switch (block.Kind)
            {
                case HtmlBlockKind.Heading when Section.Refuses(content, "a heading", warnings, ref refusals):
                    // A heading too long to be an address is text, and the document says so.
                    at = Append(content, lines);
                    break;

                case HtmlBlockKind.Heading:
                    FlushSection();
                    hasHeadings = true;
                    if (block.Level == 1 && title == null)
                        title = content;
                    at = Append(content, lines);
                    while (stack.Count > 0 && stack[^1].Level >= block.Level)
                        stack.RemoveAt(stack.Count - 1);
                    stack.Add((block.Level, content));
                    path = Section.PathOf(stack.Select(s => s.Title).ToList(), warnings);
                    bodyStart = at + content.Length;
                    headingStart = at;
                    break;

                case HtmlBlockKind.Code:
                    // The fence lines are the format's own and hold no text of the file.
                    var fence = "```" + block.Language + "\n";
                    var none = (SourceLines.None, SourceLines.None);
                    at = Append(fence + content + "\n```", lines.Prepend(none).Append(none));
                    contentAt = at + fence.Length;
                    codeBlocks.Add(new CodeBlock(block.Language, content, path, contentAt, contentAt + content.Length));
                    break;

                default:
                    at = Append(content, lines);
                    break;
            }
            placer.Laid(index, at, sb.Length, content, contentAt < 0 ? at : contentAt, origins);
        }
        // A page read no further ends at its last section.
        if (!capped)
            FlushSection();
        if (Section.MoreRefused(refusals) is { } more)
            warnings.Add(more);

        var normalized = sb.ToString();
        if (!hasHeadings)
            sections = Section.Whole(normalized, 0, normalized.Length);
        if (first.Count == 0)
            Line((SourceLines.None, SourceLines.None));
        return new StructuredDocument(title, sections, codeBlocks, normalized, warnings)
        {
            Lines = new SourceLines(new TextLines(normalized), first, last),
            ListItems = placer.Placed()
        };
    }
}
