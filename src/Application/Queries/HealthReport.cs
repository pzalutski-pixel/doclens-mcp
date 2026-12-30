using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Providers;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// Corpus stats, sync mode, the models and where each stands, the open corpus's vectors, schema version and
/// the settings that bound a call. It never synchronizes, embeds, loads a model or hashes a file; the answer's
/// reasons say the corpus was not verified.
/// </summary>
internal sealed class HealthReport
{
    private readonly ICorpusContextProvider _corpus;
    private readonly SyncGate _sync;
    private readonly CorpusStatistics _statistics;
    private readonly ProviderSet _providers;
    private readonly EmbeddingWorker _embeddings;
    private readonly FormatRegistry _formats;
    private readonly DocLensConfig _config;

    public HealthReport(ICorpusContextProvider corpus, SyncGate sync, CorpusStatistics statistics, ProviderSet providers,
        EmbeddingWorker embeddings, FormatRegistry formats, DocLensConfig config)
    {
        _corpus = corpus;
        _sync = sync;
        _statistics = statistics;
        _providers = providers;
        _embeddings = embeddings;
        _formats = formats;
        _config = config;
    }

    public HealthResponse Build()
    {
        var open = _corpus.Current;
        var loaded = open != null;

        // Every `open!` below is guarded by `loaded`, and the index file lies in
        // its corpus's folder, so its path has a directory.
        object corpus = loaded
            ? new LoadedCorpusSection(true, open!.CorpusId, open.CorpusPath.Replace('\\', '/'),
                CorpusLocation.Slashes(Path.GetDirectoryName(open.Index.FilePath)!), CorpusLocation.Slashes(open.Index.FilePath), open.Connector.Name,
                _sync.LastSyncReport?.ExcludedEntries ?? 0, Cost(_sync.LastSyncReport), _statistics.Counts(Scope.Corpus))
            : new UnloadedCorpusSection(false);

        return new HealthResponse(
            new ServerSection(ServerIdentity.Name, ServerIdentity.Version, _formats.ContentTypes),
            corpus,
            new SyncSection(_config.SyncName, loaded ? open!.Meta.LastVerifiedAt : null, _sync.LastSyncReport),
            new ModelsSection(_providers.EmbeddingReport(), _providers.RerankerReport()),
            loaded ? Vectors(open!) : null,
            CorpusSchema.Version,
            _config.TimeoutSeconds,
            _config.LoadTimeoutSeconds,
            _config.MaxResults,
            _config.AbsolutePaths);
    }

    /// <summary>
    /// The open corpus's vectors as they stand: the profile, the pieces embedded and waiting, and the worker's last
    /// failure, why no vector is made, or that embeddings are off.
    /// </summary>
    private VectorsSection Vectors(OpenedCorpus open)
    {
        var vectors = open.Vectors;
        var problem = vectors.Unavailable ?? _embeddings.Failure
            ?? (vectors.Embeds ? null : _providers.EmbeddingReport().Problem);
        return new VectorsSection(vectors.Embeds ? _providers.Embedder?.Name : null, vectors.Profile, vectors.EmbeddedPieces,
            vectors.WaitingPieces(open), problem);
    }

    /// <summary>
    /// What the last verification cost, in sources. Null until one has run —
    /// health_check does not verify, so this is the last other call's figure and
    /// never this one's.
    /// </summary>
    private static LastSyncSection? Cost(SyncReport? report) =>
        report == null
            ? null
            : new LastSyncSection(report.SourcesFetched, report.SourcesSkipped, report.SourcesReadUnchanged,
                report.SourcesAdded, report.SourcesChanged, report.SourcesRemoved);
}
