using System.Globalization;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Parsers;
using Markdig.Syntax;

namespace DocLensMcp.Ingestion;

/// <summary>
/// A Markdown text's blocks as CommonMark reads them, by Markdig's block parsers alone: doclens reads
/// headings, fences and list items and no inline structure, so no inline parser runs and each block keeps the
/// lines it was read from. Markdig cannot be stopped inside a parse, so its input is bounded before it
/// starts: at most <see cref="MaxLines"/> lines, and no text whose setext underlines and link
/// definitions, each of which rescans the blocks beside it, could cost more than
/// <see cref="MaxRescans"/> steps. A parse that nests blocks past <see cref="MaxDepth"/> is stopped on
/// the line that does. A text the parser is not given, or stops on, is read as paragraphs, with the
/// reason as the document's warning. The call's token is checked as the tree is walked.
/// </summary>
internal static class CommonMarkTree
{
    /// <summary>The most lines of one document Markdig is given; a longer one is read to there and no further.</summary>
    public const int MaxLines = 500_000;

    /// <summary>
    /// The most steps the parser's rescans may cost one text, bounded as the
    /// lines that may be a setext underline or hold a link definition times
    /// the lines that may be blocks beside them: about a second of parsing.
    /// </summary>
    public const long MaxRescans = 1_000_000_000;

    /// <summary>How deep Markdig nests blocks before it refuses a text: its own bound, stated here.</summary>
    public const int MaxDepth = 128;

    /// <summary>The most characters of two lines of a setext heading read again to tell a table from a heading.</summary>
    private const int MaxTableHead = 4096;

    private static readonly MarkdownPipeline _blocks = Blocks();
    private static readonly MarkdownPipeline _tables = new MarkdownPipelineBuilder().UsePipeTables().Build();

    private static MarkdownPipeline Blocks()
    {
        var builder = new MarkdownPipelineBuilder { MaximumNestingDepth = MaxDepth }.UsePreciseSourceLocation();
        builder.InlineParsers.Clear();
        foreach (var parser in builder.BlockParsers)
            parser.Closed += KeepLines;
        builder.BlockParsers.Insert(0, new DepthGuard());
        return builder.Build();
    }

    /// <summary>
    /// Markdig checks a text's depth only once all its blocks are read, and a block nested one level
    /// deeper on each line costs every later line a pass over all the blocks open above it, so such a
    /// text costs the cube of its lines. This parser opens nothing; it is asked first on every line and
    /// stops the parse as soon as the open blocks nest past <see cref="MaxDepth"/>.
    /// </summary>
    private sealed class DepthGuard : BlockParser
    {
        public override BlockState TryOpen(BlockProcessor processor)
        {
            var depth = 0;
            for (Block? open = processor.CurrentContainer; open != null && depth <= MaxDepth; open = open.Parent)
                depth++;
            return depth > MaxDepth ? throw new NestedTooDeepException() : BlockState.None;
        }
    }

    /// <summary>What <see cref="DepthGuard"/> stops a parse with.</summary>
    private sealed class NestedTooDeepException : Exception
    {
    }

    /// <summary>A block closed is never read for inlines, so it keeps the lines it was read from.</summary>
    private static void KeepLines(BlockProcessor processor, Block block)
    {
        if (block is LeafBlock leaf)
            leaf.ProcessInlines = false;
    }

    /// <summary>
    /// The tree of lines <paramref name="first"/> up to <paramref name="last"/>
    /// of the text, its offsets counted from the start of line
    /// <paramref name="first"/>; or null when the text is not parsed, with the
    /// reason added to <paramref name="warnings"/>.
    /// </summary>
    public static MarkdownDocument? Parse(TextLines lines, int first, int last, List<string> warnings)
    {
        var rescans = Rescans(lines, first, last);
        if (rescans > MaxRescans / Math.Max(1, last - first))
        {
            warnings.Add($"the document has {rescans} lines that may underline a heading or define a link among its {last - first} lines, "
                + "more than are parsed in bounded time; it is read as paragraphs, with no headings and no code blocks");
            return null;
        }
        var from = lines.Start(first);
        try
        {
            return Markdown.Parse(lines.Text[from..Math.Max(from, lines.End(last - 1))], _blocks);
        }
        catch (Exception e) when (e is NestedTooDeepException || e.GetType() == typeof(ArgumentException))
        {
            // Markdig refuses a text nested past its own bound, within one line, with a plain ArgumentException.
            warnings.Add($"the document nests its blocks more than {MaxDepth} deep; it is read as paragraphs, with no headings and no code blocks");
            return null;
        }
    }

    /// <summary>
    /// How many lines may make the parser scan the blocks beside them again: a
    /// line under a line that is not empty and that, past the blanks and
    /// <c>&gt;</c> of its containers, is one run of <c>=</c> or of <c>-</c>,
    /// and every <c>]:</c>, which each link definition holds. Read in one pass.
    /// </summary>
    private static long Rescans(TextLines lines, int first, int last)
    {
        var text = lines.Text;
        long found = 0;
        var to = lines.End(last - 1);
        for (var at = text.IndexOf("]:", lines.Start(first), StringComparison.Ordinal); at >= 0 && at < to;
             at = text.IndexOf("]:", at + 2, StringComparison.Ordinal))
            found++;
        for (var line = first + 1; line < last; line++)
        {
            var span = lines.Span(line).TrimStart(" \t>");
            if (span.Length > 0 && span[0] is ('=' or '-') && !span.TrimEnd(" \t").ContainsAnyExcept(span[0])
                && lines.Span(line - 1).Length > 0)
                found++;
        }
        return found;
    }

    /// <summary>
    /// Every heading, fenced code block and list item of the tree, wherever it sits — in
    /// a list item, a block quote — in document order, an item before what it holds, the token looked at
    /// every <see cref="Section.ReadsPerCheck"/> blocks. An HTML block and an
    /// indented code block are leaves: what they hold is no heading, no fence and no item. Each comes with its index
    /// among the blocks of its container.
    /// </summary>
    public static IEnumerable<(Block Block, int Index)> Structure(MarkdownDocument document, CancellationToken cancellationToken)
    {
        var open = new Stack<(ContainerBlock Container, int Next)>();
        open.Push((document, 0));
        var read = 0;
        while (open.TryPop(out var top))
        {
            if (top.Next >= top.Container.Count)
                continue;
            open.Push((top.Container, top.Next + 1));
            if (++read % Section.ReadsPerCheck == 0)
                cancellationToken.ThrowIfCancellationRequested();
            switch (top.Container[top.Next])
            {
                case HeadingBlock heading:
                    yield return (heading, top.Next);
                    break;
                case FencedCodeBlock fence:
                    yield return (fence, top.Next);
                    break;
                case ListItemBlock item:
                    yield return (item, top.Next);
                    open.Push((item, 0));
                    break;
                case ContainerBlock inner:
                    open.Push((inner, 0));
                    break;
            }
        }
    }

    /// <summary>
    /// The number of the item at <paramref name="index"/> in its list, as CommonMark numbers a numbered list: the number its
    /// first item is written with, then one more for each item after it, whatever they are written with; null in a
    /// bulleted list.
    /// </summary>
    public static int? NumberOf(ListItemBlock item, int index)
    {
        if (item.Parent is not ListBlock { IsOrdered: true } list
            || !int.TryParse(list.OrderedStart ?? list.DefaultOrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var start))
            return null;
        // CommonMark writes a list's first number in at most nine digits, so counting on from it stays within an int.
        return start + index;
    }

    /// <summary>How many list items hold <paramref name="item"/>.</summary>
    public static int DepthOf(ListItemBlock item)
    {
        var depth = 0;
        for (var parent = item.Parent; parent != null; parent = parent.Parent)
        {
            if (parent is ListItemBlock)
                depth++;
        }
        return depth;
    }

    /// <summary>The lines a leaf block was read from, its containers' markers and indentation taken off.</summary>
    public static IEnumerable<string> LinesOf(LeafBlock block)
    {
        for (var i = 0; i < block.Lines.Count; i++)
            yield return block.Lines.Lines[i].Slice.ToString();
    }

    /// <summary>A heading's text: its lines, each trimmed, joined by one space.</summary>
    public static string TextOf(HeadingBlock heading) => string.Join(' ', LinesOf(heading).Select(line => line.Trim()));

    /// <summary>
    /// Whether a setext heading is a paragraph and a table, as GitHub's
    /// Markdown reads a table that interrupts a paragraph: a line and a
    /// delimiter row of as many cells right under it, anywhere in the
    /// paragraph, begin a table that runs to the underline, and the lines
    /// above them stay a paragraph. CommonMark has no tables, and Markdig reads
    /// one only at a paragraph's start, so each line that may be a delimiter
    /// row is read again with the line above it as a paragraph of its own,
    /// when one of the two holds a pipe, as a table's rows do.
    /// </summary>
    public static bool IsTable(HeadingBlock heading)
    {
        if (!heading.IsSetext || heading.Lines.Count < 2)
            return false;
        var above = (string?)null;
        foreach (var line in LinesOf(heading))
        {
            if (above != null && MayDelimit(line) && (line.Contains('|', StringComparison.Ordinal) || above.Contains('|', StringComparison.Ordinal))
                && above.Length + line.Length <= MaxTableHead
                && Markdown.Parse(above + "\n" + line, _tables) is { Count: > 0 } read && read[0] is Table)
                return true;
            above = line;
        }
        return false;
    }

    /// <summary>Whether a line may be a table's delimiter row: pipes, dashes, colons and blanks, a dash among them.</summary>
    private static bool MayDelimit(string line) => line.Contains('-', StringComparison.Ordinal) && !line.AsSpan().ContainsAnyExcept("|-: \t");
}
