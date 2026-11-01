using AngleSharp;
using AngleSharp.Html.Parser;

namespace DocLensMcp.Ingestion;

/// <summary>
/// An HTML text's blocks as the HTML standard's parsing algorithm reads it, by AngleSharp, given the
/// decoded text and never its bytes. AngleSharp is not linear everywhere and reads three shapes of
/// markup by calls nested as deep as the markup runs, and a stack overflow is the one failure no
/// exception reports, so its input and its work are bounded. Before it starts: a text with a run of
/// more than <see cref="MaxBangs"/> <c>--!</c> (each read by three nested calls in a comment's ending)
/// or more than <see cref="MaxEmptyEndTags"/> <c>&lt;/&gt;</c> (each read by three in the tokenizer) is
/// not parsed. While it reads: more than <see cref="MaxPreChain"/> consecutive pre or listing start
/// tags, each reading the next token by a nested call, stop it, as do the bounds of
/// <see cref="HtmlParseGuard"/> and <see cref="HtmlParseCost"/>; a text past the node bound is read to
/// where the parse stopped. With every bound at its deepest, a parse uses at most 172 KiB of stack
/// under the least optimizing JIT, on the dedicated thread every parse runs on. A text not parsed, or
/// stopped by a bound, is read as paragraphs, with the reason as the document's warning.
/// </summary>
internal static class HtmlTree
{
    /// <summary>The most <c>--!</c> one run of dashes and exclamation marks may hold.</summary>
    public const int MaxBangs = 128;

    /// <summary>The most <c>&lt;/&gt;</c> one run may hold, each written right after the one before.</summary>
    public const int MaxEmptyEndTags = 128;

    /// <summary>The most pre or listing start tags in a row, each read by a call nested in the one before.</summary>
    public const int MaxPreChain = 16;

    /// <summary>
    /// The text's blocks and list items in document order, each block traced to the file's lines through
    /// <paramref name="origins"/> (the file's line each line of the text was read from), or null when it is
    /// not parsed, with the reason added to <paramref name="warnings"/>; what the document ends inside, and
    /// where it is read to, are added there too.
    /// </summary>
    public static HtmlContent? Read(string text, IReadOnlyList<int> origins, List<string> warnings, CancellationToken cancellationToken)
    {
        if (Refusal(text) is { } refusal)
        {
            warnings.Add(refusal);
            return null;
        }
        try
        {
            return Blocks(text, origins, warnings, cancellationToken);
        }
        catch (HtmlParseGuard.RefusedException refused)
        {
            warnings.Add(refused.Message);
            return null;
        }
    }

    private static HtmlContent Blocks(string text, IReadOnlyList<int> origins, List<string> warnings, CancellationToken cancellationToken)
    {
        var guard = new HtmlParseGuard(text, cancellationToken);
        using var context = BrowsingContext.New(guard.Configuration());
        var parser = new HtmlParser(guard.Options(), context);
        parser.Error += guard.OnError;
        try
        {
            using var document = parser.ParseDocument(text);
            warnings.AddRange(guard.Unterminated());
            return HtmlBlocks.Of(document, new HtmlSourceCursor(guard.Characters, new TextLines(text), origins), cancellationToken);
        }
        catch (HtmlParseGuard.CutException cut)
        {
            // The tree the parser had built when it stopped, before the token that passed the bound: the document read to there.
            warnings.Add($"the document makes more than {HtmlParseGuard.MaxNodes} nodes; it is read to offset {cut.At} and no further");
            using var document = cut.Document;
            return HtmlBlocks.Of(document, new HtmlSourceCursor(guard.Characters, new TextLines(text), origins), cancellationToken);
        }
    }

    /// <summary>Why the text is not given to the parser, or null when it is; read in one pass each.</summary>
    private static string? Refusal(string text)
    {
        const string asParagraphs = "it is read as paragraphs, with no headings and no code blocks";
        return LongestBangRun(text) > MaxBangs
            ? $"the document has a run of more than {MaxBangs} --! in a row; {asParagraphs}"
            : LongestEmptyEndTagRun(text) > MaxEmptyEndTags
                ? $"the document has a run of more than {MaxEmptyEndTags} </> in a row; {asParagraphs}"
                : null;
    }

    /// <summary>
    /// The most <c>--!</c> a run of dashes and exclamation marks holds: a
    /// comment's ending reads each by three calls nested in the ones before,
    /// and any other character, or an exclamation mark not after two dashes,
    /// ends the nesting.
    /// </summary>
    private static int LongestBangRun(string text)
    {
        var (longest, run) = (0, 0);
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at] == '-')
                continue;
            if (text[at] == '!' && at >= 2 && text[at - 1] == '-' && text[at - 2] == '-')
                longest = Math.Max(longest, ++run);
            else
                run = 0;
        }
        return longest;
    }

    /// <summary>
    /// The most <c>&lt;/&gt;</c> written one right after another: the
    /// tokenizer reads the text after each by a call nested in the one that
    /// read it, and any other character ends the nesting.
    /// </summary>
    private static int LongestEmptyEndTagRun(string text)
    {
        var (longest, run) = (0, 0);
        var end = -1;
        for (var at = text.IndexOf("</>", StringComparison.Ordinal); at >= 0; at = text.IndexOf("</>", at + 3, StringComparison.Ordinal))
        {
            run = at == end ? run + 1 : 1;
            longest = Math.Max(longest, run);
            end = at + 3;
        }
        return longest;
    }
}
