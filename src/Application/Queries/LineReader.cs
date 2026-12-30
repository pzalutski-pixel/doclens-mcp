using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// Lines of a document as its file holds them now: read through the corpus's connector and decoded by its format as a
/// sync decodes it, and numbered as <see cref="FileLines"/> numbers them. The lines asked for come back as written, joined
/// by line feeds, up to the file's last line and at most a cap of characters, as <see cref="CitedText.Cut"/> cuts them.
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

        var lines = FileLines.Of(file.Text);
        if (asked.First > lines.Count)
            return Failed(ErrorCodes.UnitNotFound, Invariant($"{id} has {lines.Count} lines; line {asked.First} is past its end"));
        var last = Math.Min(asked.Last, lines.Count);
        var cut = CitedText.Of(lines, asked with { Last = last }).Cut(cap, id, last);
        // The lines are of the file as it is now, which may have been saved since the document was indexed.
        var facts = DocumentFacts.Of(source with { SignalTime = file.Made is { } saved ? Timestamps.Format(saved) : "" });
        var data = new GetLinesResponse(id, new LineRange(asked.First, cut.Through ?? last), lines.Count, facts, cut.Text, cut.Shortfall != null);
        return new ResolvedContent(data, new[] { "search", "get" }, null, cut.Shortfall == null ? Array.Empty<string>() : new[] { cut.Shortfall },
            source.Id);
    }

    private static ResolvedContent Failed(string code, string message) =>
        ResolvedContent.Failed(new DocLensError { Code = code, Message = message, Hint = Hint });
}
