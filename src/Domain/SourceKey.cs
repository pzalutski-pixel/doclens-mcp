using System.Globalization;

namespace DocLensMcp.Domain;

/// <summary>
/// The readable address of source context: <c>source-id</c> for a document, <c>source-id#Heading / Sub</c>
/// for a section, and <c>source-id#Heading / Sub@2</c> for a piece, the second piece under that heading
/// path, counted from 1 in document order. Text before a document's first heading, and a document with
/// no headings, has the empty path: <c>source-id#@1</c>. The source id is the connector's stable id (a
/// forward-slash relative path for files). An optional trailing span, <c>@start-end</c>, is a character
/// range inside the text the rest of the key names. <c>source-id:first-last</c>, or <c>source-id:line</c>,
/// names lines of the file as written instead, counted from 1. <c>get</c> resolves every form, and since a path and a
/// heading may each hold a #, it reads a key by <see cref="Readings"/> against the documents the corpus holds.
/// </summary>
internal sealed record SourceKey(string SourceId, string? HeadingPath, int? SpanStart, int? SpanEnd)
{
    /// <summary>The piece's position under its heading path, counted from 1; null for a key that names a section or a document.</summary>
    public int? Position { get; init; }

    /// <summary>The lines of the file a key of the line form names, as written; null for a key of any other form.</summary>
    public LineRange? Lines { get; init; }

    /// <summary>
    /// The fragment as written, its span taken off, @ and position included: the heading path a key names
    /// when its heading itself ends in @ and a number. Null for a key with no fragment.
    /// </summary>
    public string? Fragment { get; init; }

    public string Format()
    {
        var key = SourceId;
        if (Lines is { } lines)
        {
            return lines.First == lines.Last
                ? string.Create(CultureInfo.InvariantCulture, $"{key}:{lines.First}")
                : string.Create(CultureInfo.InvariantCulture, $"{key}:{lines.First}-{lines.Last}");
        }
        if (HeadingPath != null || Position != null)
            key += "#" + HeadingPath;
        if (Position != null)
            key += "@" + Position.Value.ToString(CultureInfo.InvariantCulture);
        if (SpanStart != null && SpanEnd != null)
            key += $"@{SpanStart}-{SpanEnd}";
        return key;
    }

    /// <summary>
    /// The key read with its source id ending before its first #: the reading of a key whose source id holds no #, and
    /// the one a missing source is reported by when no reading of <see cref="Readings"/> names a document.
    /// </summary>
    public static SourceKey Parse(string key)
    {
        var (text, start, end) = WithoutSpan(key);
        var hash = text.IndexOf('#');
        if (hash < 0 && start == null && LineForm(text) is var (source, lines))
            return new SourceKey(NormalizeSourceId(source), null, null, null) { Lines = lines };
        if (hash < 0)
            return new SourceKey(NormalizeSourceId(text), null, start, end);
        return AtFragment(NormalizeSourceId(text[..hash]), text[(hash + 1)..], start, end);
    }

    /// <summary>
    /// Every way to read a key, in the order <c>get</c> tries them against the corpus's documents: the lines of a file,
    /// the key whole as a source id, then the key cut at each #, the longest source id first. A file's path may hold a #
    /// and so may a heading, so no one # is the cut, and only the documents the corpus holds can say which is: the first
    /// reading whose source id names one is the key's. A reading whose source id has a <c>..</c> segment is none. Each
    /// source id is given to <paramref name="relativize"/> before it is normalized, so a path inside the corpus written in
    /// full becomes its id on every OS, before a leading / is folded away.
    /// </summary>
    public static IEnumerable<SourceKey> Readings(string key, Func<string, string>? relativize = null)
    {
        var (text, start, end) = WithoutSpan(key);
        if (start == null && LineForm(text) is var (source, lines) && Normalized(source, relativize) is { } lined)
            yield return new SourceKey(lined, null, null, null) { Lines = lines };
        if (Normalized(text, relativize) is { } whole)
            yield return new SourceKey(whole, null, start, end);
        for (var hash = text.LastIndexOf('#'); hash >= 0; hash = hash == 0 ? -1 : text.LastIndexOf('#', hash - 1))
        {
            if (Normalized(text[..hash], relativize) is { } id)
                yield return AtFragment(id, text[(hash + 1)..], start, end);
        }
    }

    /// <summary>The key trimmed and without its span, and the span: <c>@start-end</c> after the key's last @.</summary>
    private static (string Text, int? Start, int? End) WithoutSpan(string key)
    {
        var text = key.Trim();
        var at = text.LastIndexOf('@');
        if (at > 0)
        {
            var range = text[(at + 1)..].Split('-');
            if (range.Length == 2 && int.TryParse(range[0], out var s) && int.TryParse(range[1], out var e))
                return (text[..at], s, e);
        }
        return (text, null, null);
    }

    /// <summary>The key of a section or a piece of <paramref name="sourceId"/>: the fragment after the #, a position after its last @.</summary>
    private static SourceKey AtFragment(string sourceId, string fragment, int? start, int? end)
    {
        var whole = fragment.Trim();
        int? position = null;
        var mark = fragment.LastIndexOf('@');
        if (mark >= 0 && int.TryParse(fragment[(mark + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
        {
            position = n;
            fragment = fragment[..mark];
        }
        return new SourceKey(sourceId, fragment.Trim(), start, end) { Position = position, Fragment = whole };
    }

    /// <summary>
    /// The source id and lines of a key that ends in a colon and a line number, or two joined by a hyphen, written
    /// plainly; null for any other key. Whether the lines name any of the file is the resolver's to say.
    /// </summary>
    private static (string Source, LineRange Lines)? LineForm(string text)
    {
        var colon = text.LastIndexOf(':');
        if (colon <= 0)
            return null;
        var numbers = text[(colon + 1)..].Split('-');
        if (numbers.Length > 2 || !int.TryParse(numbers[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first))
            return null;
        var last = first;
        if (numbers.Length == 2 && !int.TryParse(numbers[1], NumberStyles.None, CultureInfo.InvariantCulture, out last))
            return null;
        return (text[..colon], new LineRange(first, last));
    }

    /// <summary>
    /// Makes a source id a forward-slash relative path whatever the caller's OS. A <c>..</c> segment
    /// could reach a file outside the corpus, and folding it away would answer about a file the
    /// caller never named, so it throws <see cref="ArgumentException"/> instead.
    /// </summary>
    public static string NormalizeSourceId(string id) =>
        Normalized(id) ?? throw new ArgumentException($"A source id may not contain a '..' segment: {id.Trim()}");

    /// <summary>
    /// The source id as <see cref="NormalizeSourceId"/> makes it, after <paramref name="relativize"/> when one is given, or
    /// null when it has a <c>..</c> segment.
    /// </summary>
    private static string? Normalized(string id, Func<string, string>? relativize = null)
    {
        var trimmed = id.Trim();
        var normalized = (relativize == null ? trimmed : relativize(trimmed)).Replace('\\', '/').TrimStart('/');
        return normalized.Split('/').Contains("..") ? null : normalized;
    }
}
