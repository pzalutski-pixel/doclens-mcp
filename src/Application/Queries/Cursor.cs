using System.Globalization;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// The cursor map passes back and forth, <c>offset.digest</c>: the next page's offset and a digest of
/// the ordered ids of the whole list the page was cut from. The next page is cut from that list as it
/// is now, and refused only when the list differs, since an item would then be shown twice or never; a
/// change to anything outside the list never refuses it. A search's cursor, whose ranking may move while
/// the corpus stays as it was, is a <see cref="SearchCursor"/>, built on the same digests.
/// </summary>
internal static class Cursor
{
    public const string Hint = "Pass back the nextCursor value from the previous page.";

    /// <summary>What a caller whose cursor is from before a change is told to do.</summary>
    public const string StaleHint = "Start again from the first page: call without a cursor.";

    /// <summary>How many hex digits of the list's digest a cursor carries.</summary>
    public const int DigestDigits = 12;

    /// <summary>
    /// The offset a cursor names and the digest of the list it was cut from: offset 0 and no digest
    /// for no cursor, and offset -1 for a cursor doclens did not issue, including a bare offset.
    /// </summary>
    public static (int Offset, string? Digest) Parse(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return (0, null);
        var parts = cursor.Trim().Split('.');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && IsDigest(parts[1])
            ? (n, parts[1])
            : (-1, null);
    }

    /// <summary>The next page's cursor into <paramref name="list"/>, the whole list the page was cut from, or null when this page was the last.</summary>
    public static string? Next(int offset, int returned, IReadOnlyList<string> list) =>
        offset + returned < list.Count ? $"{(offset + returned).ToString(CultureInfo.InvariantCulture)}.{Digest(list)}" : null;

    /// <summary>The digest of a list, its ids in their order, cut to a few digits a caller carries back.</summary>
    public static string Digest(IEnumerable<string> ids) => ContentHash.Of(string.Join('\n', ids))[..DigestDigits];

    /// <summary>Whether <paramref name="text"/> is written as a digest is: <see cref="DigestDigits"/> lowercase hex digits.</summary>
    public static bool IsDigest(string text) => text.Length == DigestDigits && text.All(char.IsAsciiHexDigitLower);

    /// <summary>Whether a page may be cut from <paramref name="list"/> for a cursor naming <paramref name="digest"/>: no cursor, or the cursor's own list.</summary>
    public static bool IsOf(string? digest, IEnumerable<string> list) => digest == null || digest == Digest(list);

    /// <summary>What a caller is told of a cursor cut from a list the corpus no longer holds.</summary>
    public static string Stale(string cursor) =>
        $"The corpus changed since the page cursor '{QuotedText.Of(cursor)}' came from; the next page would be of another list";
}
