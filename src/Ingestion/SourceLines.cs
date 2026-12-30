using System.Globalization;
using static System.FormattableString;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Where each line of a document's normalized text came from in the file as written, so any span of that
/// text is cited by the file's own line numbers, counted from 1. A line holds text from a range of the
/// file's lines (exactly one, for a format whose text is the file's own lines), from none (a blank line,
/// or a line the format wrote itself, such as the fence around an HTML <c>pre</c>), or from lines that
/// cannot be traced.
/// </summary>
internal sealed class SourceLines
{
    /// <summary>The first line of a line that holds no text of the file.</summary>
    public const int None = 0;

    /// <summary>The first line of a line whose text cannot be traced to the file's lines.</summary>
    public const int Untraced = -1;

    private readonly TextLines _lines;
    private readonly IReadOnlyList<int> _first;
    private readonly IReadOnlyList<int> _last;

    /// <param name="lines">The normalized text's lines.</param>
    /// <param name="first">Per line of the text, the first line of the file its text came from, or <see cref="None"/> or <see cref="Untraced"/>.</param>
    /// <param name="last">Per line of the text, the last line of the file its text came from.</param>
    public SourceLines(TextLines lines, IReadOnlyList<int> first, IReadOnlyList<int> last)
    {
        _lines = lines;
        _first = first;
        _last = last;
    }

    /// <summary>
    /// The lines of a normalized text that are each one line of the file: <paramref name="origins"/> holds, per
    /// line, the index from 0 of the file's line it was read from, as <see cref="TextNormalizer"/> reports it. A
    /// blank line holds none.
    /// </summary>
    public static SourceLines OneToOne(TextLines lines, IReadOnlyList<int> origins)
    {
        var first = new int[lines.Count];
        for (var line = 0; line < lines.Count; line++)
            first[line] = lines.Span(line).IsEmpty ? None : origins[line] + 1;
        return new SourceLines(lines, first, first);
    }

    /// <summary>
    /// The lines of the file the text from <paramref name="start"/> to <paramref name="end"/> occupies, from
    /// the first any of it came from to the last. A span that starts or ends inside a line of the text has
    /// that whole line's range. Null when the span holds no text of the file, or any of it cannot be traced.
    /// </summary>
    public LineRange? Of(int start, int end)
    {
        if (end <= start)
            return null;
        var (first, last) = (int.MaxValue, None);
        for (var line = _lines.LineOf(start); line <= _lines.LineOf(end - 1); line++)
        {
            if (_first[line] == Untraced)
                return null;
            if (_first[line] == None)
                continue;
            first = Math.Min(first, _first[line]);
            last = Math.Max(last, _last[line]);
        }
        return last == None ? null : new LineRange(first, last);
    }

    /// <summary>
    /// The lines of the file each line of the text from <paramref name="start"/> to <paramref name="end"/> holds text from,
    /// written for the index to keep beside the range <see cref="Of"/> gives the span, which <see cref="Read"/> reads back:
    /// <c>12</c>, <c>12-14</c>, <c>0</c> for a line that holds none and <c>?</c> for one that cannot be traced. Null when the
    /// range says it all: each line of the span is the line of the file after the last, from the range's first on.
    /// </summary>
    public string? MapOf(int start, int end)
    {
        if (end <= start)
            return null;
        var from = _lines.LineOf(start);
        var lines = Enumerable.Range(from, _lines.LineOf(end - 1) - from + 1)
            .Select(line => (First: _first[line], Last: _last[line])).ToList();
        if (Of(start, end) is { } range && !lines.Where((l, i) => l.First != None && l != (range.First + i, range.First + i)).Any())
            return null;
        return string.Join(' ', lines.Select(l => l.First == Untraced ? "?"
            : l.First == l.Last ? Invariant($"{l.First}")
            : Invariant($"{l.First}-{l.Last}")));
    }

    /// <summary>
    /// The lines of the file each of the <paramref name="count"/> lines of a span's text holds text from, first and last, or
    /// <see cref="None"/> or <see cref="Untraced"/> twice, from the span's range and its map as <see cref="MapOf"/> wrote it.
    /// </summary>
    public static IReadOnlyList<(int First, int Last)> Read(LineRange? range, string? map, int count)
    {
        if (map == null)
        {
            return Enumerable.Range(range?.First ?? 0, count).Select(line => range == null ? (Untraced, Untraced)
                : line <= range.Last ? (line, line) : (None, None)).ToList();
        }
        return map.Split(' ').Select(line =>
        {
            if (line == "?")
                return (Untraced, Untraced);
            var ends = line.Split('-').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToList();
            return (ends[0], ends[^1]);
        }).ToList();
    }
}
