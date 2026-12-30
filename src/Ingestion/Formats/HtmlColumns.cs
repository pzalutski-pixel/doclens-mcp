using System.Globalization;
using AngleSharp.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The columns of a table being read, as the HTML standard forms a table: a cell stands in its row's first column that
/// no cell before it takes, and takes as many columns and rows as its colspan and rowspan say, the rows no further than
/// the end of their group. The first <see cref="Max"/> columns are told apart, which bounds the bars a page's spans can
/// add to a row; the cells past them follow one another.
/// </summary>
internal sealed class HtmlColumns
{
    /// <summary>More than the tables people write have, and few enough that a row of bars is a line and not a page.</summary>
    public const int Max = 100;

    /// <summary>The most columns and rows the standard lets a cell span.</summary>
    private const int MaxColspan = 1000, MaxRowspan = 65_534;

    /// <summary>For each column, the first row that no cell above it reaches down into.</summary>
    private readonly int[] _free = new int[Max];
    private int _row = -1;
    // The column the row's last cell starts in, and the first after it.
    private int _last;
    private int _next;

    /// <summary>A group of rows, a thead, tbody or tfoot: no cell reaches into it from the one before.</summary>
    public void NextGroup() => Array.Clear(_free);

    public void NextRow() => (_row, _last, _next) = (_row + 1, 0, 0);

    /// <summary>Places the row's next cell; returns how many columns it starts after the cell before it, or after the row's start.</summary>
    public int Place(IElement cell)
    {
        var columns = Math.Clamp(Span(cell, "colspan"), 1, MaxColspan);
        var rows = Math.Min(Span(cell, "rowspan"), MaxRowspan);
        var at = _next;
        while (at < Max && _free[at] > _row)
            at++;
        var after = Math.Max(at - _last, _next > 0 ? 1 : 0);
        (_last, _next) = (at, Math.Min(at + columns, Max));
        // A rowspan of 0 takes every row left in the group.
        Array.Fill(_free, rows == 0 ? int.MaxValue : _row + rows, at, _next - at);
        return after;
    }

    /// <summary>The number an attribute starts with, as the standard reads one, or 1 when it is missing or starts with none.</summary>
    private static int Span(IElement cell, string attribute)
    {
        var text = cell.GetAttribute(attribute).AsSpan().TrimStart();
        if (text.StartsWith('+'))
            text = text[1..];
        var end = text.IndexOfAnyExceptInRange('0', '9');
        var digits = end < 0 ? text : text[..end];
        return digits.IsEmpty ? 1 : int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var span) ? span : int.MaxValue;
    }
}
