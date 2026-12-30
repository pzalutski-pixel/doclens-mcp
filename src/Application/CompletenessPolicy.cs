using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Computes the completeness and reasons of every response; nothing else does. An answer is complete
/// only when the operation is exact, sync verified during the query, and nothing in the corpus could
/// hide what it asks for: a source that could not be read or parsed, or that took longer to read than two calls in a
/// row had, one no format reads, text that
/// could not be decoded, or a setting that may have left a document out; a ranked answer also says how
/// many pieces are still waiting for vectors, and why when no vector can be made, and one about the whole corpus
/// says how many documents of types no format reads lie beside the ones it holds. What was wrong with reading some
/// documents counts against an answer whose text comes from them, and against one about the corpus. A reason that comes
/// from the state of the corpus rather than from the answer's own operation begins with <see cref="CorpusWide"/>.
/// </summary>
internal sealed class CompletenessPolicy
{
    private readonly ICorpusContextProvider _corpus;
    private readonly SyncGate _sync;
    private readonly EmbeddingWorker _embeddings;
    private readonly FormatRegistry _formats;
    private readonly DocLensConfig _config;

    public CompletenessPolicy(ICorpusContextProvider corpus, SyncGate sync, EmbeddingWorker embeddings, FormatRegistry formats,
        DocLensConfig config)
    {
        _corpus = corpus;
        _sync = sync;
        _embeddings = embeddings;
        _formats = formats;
        _config = config;
    }

    /// <summary>The prefix of a reason that comes from the state of the corpus and counts against every answer.</summary>
    public const string CorpusWide = "corpus-wide: ";

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    /// <summary>The contract of a tool that answers about the corpus as a whole, such as load_corpus.</summary>
    public ResponseMetadata ForCorpus(bool verified) => Build(exactOperation: true, verified, wholeCorpus: true);

    /// <summary>
    /// health_check's contract: it states every configuration warning, not only those that shape the
    /// corpus, and it is never complete because it never verifies.
    /// </summary>
    public ResponseMetadata ForHealthCheck() =>
        Assemble(Stated(_config.ConfigWarnings), exactOperation: true, verifiedThisQuery: false, wholeCorpus: true);

    /// <summary>
    /// The contract when no corpus is loaded, such as health_check before load_corpus. When the
    /// startup load from DOCLENS_CORPUS_PATH failed, its reason is included, so a client can tell a
    /// failed load from a missing setting.
    /// </summary>
    public ResponseMetadata NoCorpusLoaded()
    {
        var reasons = new List<string> { "no corpus is loaded" };
        if (_corpus.AutoLoadProblem != null)
            reasons.Add($"auto-load failed: {_corpus.AutoLoadProblem}");
        reasons.AddRange(Stated(_config.ConfigWarnings));
        return new ResponseMetadata
        {
            Completeness = Completeness.BestEffort,
            Reasons = reasons.ToArray()
        };
    }

    /// <summary>
    /// The contract of get, whose answer comes from the document <paramref name="source"/> and is exact, but may still leave
    /// out part of what its key names: <paramref name="leftOut"/>, one reason each, leads, the corpus's reasons follow, and
    /// with any of them it is not complete.
    /// </summary>
    public ResponseMetadata ForExactRetrieval(bool verifiedThisQuery, IReadOnlyList<string> leftOut, string source)
    {
        var built = Build(exactOperation: true, verifiedThisQuery, documents: new[] { source });
        return leftOut.Count == 0 ? built
            : built with { Completeness = Completeness.BestEffort, Reasons = leftOut.Concat(built.Reasons).ToArray() };
    }

    /// <summary>
    /// The contract of an answer, with the totals of a paged one and, for a ranked one, what limited its ranking as the
    /// ranking found it, stated after the reason every ranked answer gives; <paramref name="wholeCorpus"/> for one that says
    /// what the corpus holds, and <paramref name="documents"/>, by id, for one whose text comes from those alone.
    /// </summary>
    public ResponseMetadata Build(bool exactOperation, bool verifiedThisQuery, int? totalCount = null, int? returned = null,
        string? nextCursor = null, IReadOnlyList<string>? rankingProblems = null, bool wholeCorpus = false,
        IReadOnlyCollection<string>? documents = null) =>
        Assemble(Stated(_config.CorpusConfigWarnings), exactOperation, verifiedThisQuery, wholeCorpus, totalCount, returned, nextCursor,
            rankingProblems, documents);

    /// <summary>
    /// Configuration warnings as reasons. A warning about a setting that decides which files are
    /// documents is corpus-wide, since a file it left out may hold what was asked about; any other
    /// reads as logged.
    /// </summary>
    private IEnumerable<string> Stated(IEnumerable<string> warnings)
    {
        var shaping = _config.CorpusConfigWarnings.ToHashSet(StringComparer.Ordinal);
        return warnings.Select(w => shaping.Contains(w) ? CorpusWide + w : w);
    }

    private ResponseMetadata Assemble(IEnumerable<string> configWarnings, bool exactOperation, bool verifiedThisQuery, bool wholeCorpus,
        int? totalCount = null, int? returned = null, string? nextCursor = null, IReadOnlyList<string>? rankingProblems = null,
        IReadOnlyCollection<string>? documents = null)
    {
        var reasons = new List<string>();

        // The configuration warnings come first. One about a setting that decides which files are
        // documents qualifies every answer until it is fixed, since it may have left out the file
        // holding the answer.
        reasons.AddRange(configWarnings);

        if (!exactOperation)
        {
            reasons.Add("search results are ranked, not exhaustive");
            // A list the ranking could not make, or a reorder it could not finish, leaves the ranking short of what it would be.
            reasons.AddRange(rankingProblems ?? Array.Empty<string>());
        }

        if (!verifiedThisQuery)
        {
            reasons.Add(_config.Sync == SyncMode.Manual
                ? "sync mode is manual: the answer reflects the last load_corpus, not the sources on disk"
                : "the corpus was not verified against its sources during this query");
        }

        // A source the listing refused to enumerate has no row to carry a warning, so the listing's
        // warnings are stated verbatim. Its reasons follow, since a listing that could not see
        // everything may also have left sources that no longer exist.
        if (_sync.LastSyncReport is { } report)
        {
            reasons.AddRange(report.ListingWarnings.Select(w => CorpusWide + w));
            reasons.AddRange(report.Reasons.Select(r => CorpusWide + r));
            if (wholeCorpus && report.UnreadTypes is { } types)
                reasons.Add(CorpusWide + types);
        }

        // An unreadable source still answers with its last good read, which may be stale, so it is named.
        var unread = Corpus.Sources.ReadFailedIds();
        if (unread.Count > 0)
            reasons.Add(CorpusWide + UnreadSources(unread));
        // A document that could not be parsed, or that two calls in a row ran out of time reading, waits for a reason
        // to be read again, so it is named; the stage its failure is stored at says which of the two it is.
        var held = Corpus.Sources.ParseFailedIds();
        var outOfTime = held.Where(id => Corpus.Sources.Find(id)?.Failure is { } failure
                                         && SourceFailure.Read(failure).Stage == SourceFailure.ReadStage).ToList();
        var unparsed = held.Except(outOfTime, StringComparer.Ordinal).ToList();
        if (unparsed.Count > 0)
            reasons.Add(CorpusWide + UnparsedSources(unparsed));
        if (outOfTime.Count > 0)
            reasons.Add(CorpusWide + OutOfTimeSources(outOfTime));

        // A source of a content type with no format holds no sections, until a format exists for it or the include globs
        // stop matching it. Text that could not be decoded or parsed (a bad byte, a NUL, an unclosed comment, malformed front
        // matter) is missing from what is read of its source; each source counts once.
        reasons.AddRange(new[]
        {
            Misread(Corpus.Sources.IdsWithContentTypeNotIn(_formats.ContentTypes), documents,
                "1 source has an unsupported content type and holds no sections", "sources have unsupported content types and hold no sections"),
            Misread(Corpus.Sources.IdsWithFormatWarnings(_formats.ContentTypes), documents,
                "1 source has format warnings (part of its text could not be decoded or parsed as written)",
                "sources have format warnings (part of their text could not be decoded or parsed as written)")
        }.OfType<string>());

        // A ranked answer is ranked over the vectors there are, so the pieces still without one are counted.
        if (!exactOperation && VectorsWaiting() is { } waiting)
            reasons.Add(CorpusWide + waiting);

        return new ResponseMetadata
        {
            Completeness = reasons.Count == 0 ? Completeness.Complete : Completeness.BestEffort,
            Reasons = reasons.ToArray(),
            VerifiedAt = Corpus.Meta.LastVerifiedAt,
            TotalCount = totalCount,
            Returned = returned,
            NextCursor = nextCursor
        };
    }

    /// <summary>
    /// "N pieces are still waiting for vectors", with why when the model cannot make them or its last batch failed;
    /// null when none waits or embeddings are off.
    /// </summary>
    private string? VectorsWaiting()
    {
        if (_corpus.Current is not { } corpus)
            return null;
        var waiting = corpus.Vectors.WaitingPieces(corpus);
        if (waiting == 0)
            return null;
        if (corpus.Vectors.Unavailable is { } unavailable)
            return $"{(waiting == 1 ? "1 piece has" : $"{waiting} pieces have")} no vector, and none is made: {unavailable}";
        var pieces = waiting == 1 ? "1 piece is" : $"{waiting} pieces are";
        return _embeddings.Failure is { } failure
            ? $"{pieces} still waiting for vectors: {failure}"
            : $"{pieces} still waiting for vectors, which are made in the background";
    }

    /// <summary>"N sources could not be read in the last sync", naming the first five.</summary>
    private string UnreadSources(IReadOnlyList<string> ids) =>
        $"{ids.Count} source{(ids.Count == 1 ? "" : "s")} could not be read in the last sync: {Named(ids)}";

    /// <summary>"N sources could not be parsed", with when each is read again, naming the first five.</summary>
    private string UnparsedSources(IReadOnlyList<string> ids) => ids.Count == 1
        ? $"1 source could not be parsed; it is read again when it changes, when doclens is upgraded, or with load_corpus force: {Named(ids)}"
        : $"{ids.Count} sources could not be parsed; each is read again when it changes, when doclens is upgraded, or with load_corpus force: {Named(ids)}";

    /// <summary>"N sources took longer to read than two calls in a row had", with when each is read again, naming the first five.</summary>
    private string OutOfTimeSources(IReadOnlyList<string> ids) => ids.Count == 1
        ? $"1 source took longer to read than two calls in a row had; it is read again when it changes, when doclens is upgraded, or with load_corpus force: {Named(ids)}"
        : $"{ids.Count} sources took longer to read than two calls in a row had; each is read again when it changes, when doclens is upgraded, or with load_corpus force: {Named(ids)}";

    /// <summary>
    /// What is wrong with the sources <paramref name="ids"/>, naming the first five: with those of them the answer's
    /// <paramref name="documents"/> are, or with all, as a corpus-wide reason, when it comes from the whole corpus. Null
    /// when it is wrong with none.
    /// </summary>
    private string? Misread(IReadOnlyList<string> ids, IReadOnlyCollection<string>? documents, string one, string many)
    {
        var told = documents == null ? ids : ids.Where(documents.Contains).ToList();
        return told.Count == 0 ? null
            : $"{(documents == null ? CorpusWide : "")}{(told.Count == 1 ? one : $"{told.Count} {many}")}: {Named(told)}";
    }

    private string Named(IReadOnlyList<string> ids)
    {
        const int Shown = 5;
        var names = string.Join(", ", ids.Take(Shown).Select(Corpus.Keys.SourceId));
        return ids.Count > Shown ? $"{names}, and {ids.Count - Shown} more" : names;
    }
}
