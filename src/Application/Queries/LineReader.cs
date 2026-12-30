using System.Text;
using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// Lines of a document as its file holds them now: read through the corpus's connector and decoded by its format as a
/// sync decodes it, and numbered as every line doclens cites is, from 1, with CR LF, CR and LF each ending a line and
/// the line ending after the last line starting none. The lines asked for come back as written, joined by line feeds,
/// up to the file's last line and at most a cap of characters: whole lines while they fit, or the start of the first
/// when it alone does not, with a reason that says where the text stops.
/// </summary>
internal static class LineReader
{
    private const string Hint = "A line key is a source id, a colon and the lines: docs/file.md:120-140, "
        + "or docs/file.md:120 for one line.";

    /// <summary>
    /// The lines <paramref name="asked"/> names of <paramref name="source"/>, a document of <paramref name="corpus"/>,
    /// at most <paramref name="cap"/> characters of them.
    /// </summary>
    public static async Task<ResolvedContent> ReadAsync(OpenedCorpus corpus, SourceRow source, LineRange asked, int cap,
        CancellationToken cancellationToken)
    {
        var id = corpus.Keys.SourceId(source.Id);
        if (asked.First < 1 || asked.Last < asked.First)
        {
            return Failed(ErrorCodes.InvalidParameter,
                Invariant($"Lines {asked.First}-{asked.Last} of {id} name no lines: lines count from 1, and the last is not before the first"));
        }

        (string Text, DateTimeOffset? Made)? read;
        try
        {
            read = await corpus.Pipeline.ReadTextAsync(source.Id, cancellationToken);
        }
        catch (Exception ex) when (SourceFailure.IsSourceProblem(ex) && !cancellationToken.IsCancellationRequested)
        {
            return Failed(ErrorCodes.SourceNotFound,
                $"{id} could not be read: {SourceFailure.Describe(ex, source.Id, source.Uri, corpus.CorpusPath)}");
        }
        if (read is not { } file)
            return Failed(ErrorCodes.SourceNotFound, $"{id} is of a type no format reads, so it has no lines to give");

        var lines = Split(file.Text);
        if (asked.First > lines.Count)
            return Failed(ErrorCodes.UnitNotFound, Invariant($"{id} has {lines.Count} lines; line {asked.First} is past its end"));
        var last = Math.Min(asked.Last, lines.Count);
        var (text, through, inside) = Take(lines, asked.First, last, cap);
        var truncated = inside || through < last;
        // The lines are of the file as it is now, which may have been saved since the document was indexed.
        var facts = DocumentFacts.Of(source with { SignalTime = file.Made is { } saved ? Timestamps.Format(saved) : "" });
        var data = new GetLinesResponse(id, new LineRange(asked.First, through), lines.Count, facts, text, truncated);
        var reason = !truncated ? null
            : Invariant($"lines {asked.First}-{last} of {id} are longer than maxChars {cap}; ")
              + (inside
                  ? Invariant($"the text stops inside line {through}, after {text.Length} of its characters; a larger maxChars reads more of it")
                  : Invariant($"the text stops after line {through}; get {id}:{through + 1}-{last} reads on"));
        return new ResolvedContent(data, new[] { "search", "get" }, null, reason);
    }

    /// <summary>The lines of a file's text, numbered from 1 by their place; a byte-order mark read as text is not part of the first.</summary>
    public static List<string> Split(string text)
    {
        var body = text.TrimStart((char)0xFEFF);
        var lines = new List<string>();
        for (var at = 0; at < body.Length;)
        {
            var end = body.IndexOfAny(['\r', '\n'], at);
            if (end < 0)
            {
                lines.Add(body[at..]);
                break;
            }
            lines.Add(body[at..end]);
            at = end + (body[end] == '\r' && end + 1 < body.Length && body[end + 1] == '\n' ? 2 : 1);
        }
        return lines;
    }

    /// <summary>
    /// Lines <paramref name="first"/> to <paramref name="last"/> joined by line feeds, at most <paramref name="cap"/>
    /// characters of them, the last line the text reaches, and whether it stops inside that line: whole lines while
    /// they fit, or, when the first alone does not, its start, never splitting a surrogate pair.
    /// </summary>
    public static (string Text, int Through, bool Inside) Take(IReadOnlyList<string> lines, int first, int last, int cap)
    {
        var text = new StringBuilder();
        var through = first - 1;
        for (var line = first; line <= last; line++)
        {
            var separator = line > first ? 1 : 0;
            if (text.Length + separator + lines[line - 1].Length > cap)
                break;
            if (separator > 0)
                text.Append('\n');
            text.Append(lines[line - 1]);
            through = line;
        }
        if (through >= first)
            return (text.ToString(), through, false);
        var whole = lines[first - 1];
        return (whole[..(char.IsHighSurrogate(whole[cap - 1]) ? cap - 1 : cap)], first, true);
    }

    private static ResolvedContent Failed(string code, string message) =>
        new(null, Array.Empty<string>(), new DocLensError { Code = code, Message = message, Hint = Hint });
}
