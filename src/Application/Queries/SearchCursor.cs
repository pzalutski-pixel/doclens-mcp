using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// A search's cursor, <c>offset.asked.ranking.text.shown</c>: how many pieces the pages so far showed, the digest of
/// the question and the path they answer, since a cursor is no other search's, the digest of the ranking the last of
/// them was cut from, the digest of the corpus's text as it stood then, and a mark of each piece shown, the first five
/// bytes of the SHA-256 of its key, in base64url. A ranking moves while no text changes, as pieces gain vectors in the
/// background or the reranker finishes in one call and runs out of its time in the next, so a next page is cut from the
/// ranking as it is now with the pieces already shown left out: none shows twice, and none the ranking holds is passed
/// over. A ranking that moved as the text changed may hold an edited piece the pages before showed, so its cursor is
/// refused. The marks grow five bytes a piece, so a cursor stays under 1,400 characters at the deepest ranking a page is
/// cut from, 200 pieces.
/// </summary>
internal sealed record SearchCursor
{
    /// <summary>How many bytes of a piece's key's SHA-256 mark it; any two of 200 pieces share a mark about once in 50 million.</summary>
    private const int MarkBytes = 5;

    /// <summary>The most pieces a search ranks, <see cref="SearchService.Depth"/> of the largest page, and so the most a cursor marks.</summary>
    private const int MostPieces = 200;

    private readonly HashSet<long> _marks;
    private readonly byte[] _shown;

    private readonly string _asked;

    private SearchCursor(int offset, string asked, string ranking, string text, byte[] shown)
    {
        Offset = offset;
        _asked = asked;
        Ranking = ranking;
        Text = text;
        _shown = shown;
        _marks = Enumerable.Range(0, offset).Select(i => Packed(shown.AsSpan(i * MarkBytes, MarkBytes))).ToHashSet();
    }

    /// <summary>How many pieces the pages so far showed.</summary>
    public int Offset { get; }

    /// <summary>The digest of the ranking the last page was cut from.</summary>
    public string Ranking { get; }

    /// <summary>The digest of the corpus's text when the last page was cut.</summary>
    public string Text { get; }

    /// <summary>
    /// Reads <paramref name="text"/>: true with no cursor for none, true with the cursor for one doclens issued, and
    /// false for any other, including a bare offset.
    /// </summary>
    public static bool TryParse(string? text, out SearchCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        var parts = text.Trim().Split('.');
        if (parts.Length != 5 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
            || offset > MostPieces || !parts[1..4].All(Cursor.IsDigest)
            || !Base64Url.IsValid(parts[4], out var length) || length != offset * MarkBytes)
        {
            return false;
        }
        cursor = new SearchCursor(offset, parts[1], parts[2], parts[3], Base64Url.DecodeFromChars(parts[4]));
        return true;
    }

    /// <summary>Whether the pages so far were of a search for <paramref name="question"/> in <paramref name="scope"/>.</summary>
    public bool IsOf(string question, Scope scope) => _asked == DigestOf(question, scope);

    /// <summary>Whether a page before showed the piece at <paramref name="key"/>.</summary>
    public bool Shows(string key) => _marks.Contains(Packed(Mark(key)));

    /// <summary>
    /// The cursor of the page after one of a search for <paramref name="question"/> in <paramref name="scope"/> that showed
    /// <paramref name="shown"/>, the pieces after those of <paramref name="from"/>, cut from <paramref name="ranking"/>,
    /// each a piece's key, while the corpus's text had the digest <paramref name="text"/>.
    /// </summary>
    public static string Next(string question, Scope scope, SearchCursor? from, IReadOnlyList<string> shown,
        IReadOnlyList<string> ranking, string text)
    {
        var marks = (from?._shown ?? Array.Empty<byte>()).Concat(shown.SelectMany(Mark)).ToArray();
        var offset = (from?.Offset ?? 0) + shown.Count;
        return $"{offset.ToString(CultureInfo.InvariantCulture)}.{DigestOf(question, scope)}.{Cursor.Digest(ranking)}.{text}.{Base64Url.EncodeToString(marks)}";
    }

    /// <summary>
    /// The most characters the cursor after <paramref name="pieces"/> shown pieces takes as a string of an answer: its
    /// quotes, an offset of up to three digits, four dots, three digests and the marks in base64url.
    /// </summary>
    public static int MostCharacters(int pieces) => 2 + 3 + 4 + Cursor.DigestDigits * 3 + (pieces * MarkBytes * 4 + 2) / 3;

    /// <summary>
    /// The digest of the corpus's text as its index holds it: the corpus, the generation of its index file and how many
    /// writes its full-text index has taken, which together never repeat.
    /// </summary>
    public static string TextOf(string corpusId, TextVersion text) =>
        Cursor.Digest(new[] { corpusId, text.Generation, text.Writes.ToString(CultureInfo.InvariantCulture) });

    private static string DigestOf(string question, Scope scope) => Cursor.Digest(new[] { scope.Path, question.Trim() });

    private static byte[] Mark(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key))[..MarkBytes];

    private static long Packed(ReadOnlySpan<byte> mark)
    {
        var packed = 0L;
        foreach (var b in mark)
            packed = (packed << 8) | b;
        return packed;
    }
}
