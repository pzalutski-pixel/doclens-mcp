using Markdig.Syntax;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Pipe tables, as GitHub's Markdown reads them among the lines of a paragraph: a line, its header row, with a delimiter
/// row of as many cells right under it, anywhere in the paragraph, begins a table that runs to the paragraph's end, and the
/// lines above it stay a paragraph. Cells are parted by bars, with or without one at either end of a row; a bar right
/// after a backslash is a cell's text, and one inside a code span parts cells all the same. The rows under the delimiter
/// row may have any number of cells. CommonMark has no tables, so its reading of the paragraph may end in a setext
/// underline: the table then runs to that underline and is no heading.
/// </summary>
internal static class PipeTable
{
    /// <summary>What may stand around a cell's text and is no part of it.</summary>
    private const string Blanks = " \t\v\f";

    /// <summary>The index among a block's lines of the header row of the table they hold, or -1 when they hold none.</summary>
    public static int HeaderIn(LeafBlock block)
    {
        for (var i = 1; i < block.Lines.Count; i++)
        {
            var above = block.Lines.Lines[i - 1].Slice.AsSpan();
            var line = block.Lines.Lines[i].Slice.AsSpan();
            // One line under another with no bar in either is a paragraph, or a heading and its underline.
            if (Delimiters(line) is > 0 and var cells && (line.Contains('|') || above.Contains('|')) && cells == Cells(above))
                return i - 1;
        }
        return -1;
    }

    /// <summary>How many cells a row holds.</summary>
    private static int Cells(ReadOnlySpan<char> row)
    {
        row = row.Trim(Blanks);
        if (row.StartsWith('|'))
            row = row[1..].TrimStart(Blanks);
        if (row.IsEmpty)
            return 0;
        // A bar at the row's end closes its last cell rather than opening one more.
        var cells = Bar(row, row.Length - 1) ? 0 : 1;
        for (var at = 0; at < row.Length; at++)
        {
            if (Bar(row, at))
                cells++;
        }
        return cells;
    }

    private static bool Bar(ReadOnlySpan<char> row, int at) => row[at] == '|' && (at == 0 || row[at - 1] != '\\');

    /// <summary>How many cells a delimiter row holds, each a run of dashes with or without a colon at either end; 0 when the line is none.</summary>
    private static int Delimiters(ReadOnlySpan<char> line)
    {
        line = line.Trim(Blanks);
        if (line.StartsWith('|'))
            line = line[1..];
        if (line.EndsWith('|'))
            line = line[..^1];
        var cells = 0;
        foreach (var range in line.Split('|'))
        {
            var cell = line[range].Trim(Blanks);
            if (cell.StartsWith(':'))
                cell = cell[1..];
            if (cell.EndsWith(':'))
                cell = cell[..^1];
            if (cell.IsEmpty || cell.ContainsAnyExcept('-'))
                return 0;
            cells++;
        }
        return cells;
    }
}
