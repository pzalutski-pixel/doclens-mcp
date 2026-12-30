using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Everything that exists only while a corpus is open, created once per load: the index, the connector,
/// the ingestion pipeline and the vectors of its pieces. It is the <see cref="ICorpusContext"/> given to
/// everything that reads or writes the corpus, and exposes the index's repositories but never its store.
/// </summary>
internal sealed class OpenedCorpus : ICorpusContext
{
    private readonly IngestionPipeline _pipeline;

    /// <summary>
    /// Builds the whole corpus in one step. The pipeline reads and writes this corpus, so
    /// <paramref name="pipeline"/> builds it from this instance on the last line, once every repository is in place.
    /// </summary>
    public OpenedCorpus(CorpusIndex index, CorpusVectors vectors, EmbeddingPlan plan, ISourceConnector connector, CorpusLocation location,
        bool absolutePaths, Func<ICorpusContext, IngestionPipeline> pipeline)
    {
        Index = index;
        Vectors = vectors;
        Plan = plan;
        Connector = connector;
        CorpusPath = location.CorpusPath;
        CorpusId = location.CorpusId;
        Keys = new SourceKeyFormatter(absolutePaths, location.CorpusPath, location.IsLocal);
        _pipeline = pipeline(this);
    }

    /// <summary>The index this corpus is read from and written to: its file and its close.</summary>
    public CorpusIndex Index { get; }

    /// <summary>The vectors of this corpus's pieces for the configured profile, and its vector cache.</summary>
    public CorpusVectors Vectors { get; }

    /// <summary>What this corpus was opened to cut and embed with, and the model it waits for, if any.</summary>
    public EmbeddingPlan Plan { get; }

    public ISourceConnector Connector { get; }
    public string CorpusPath { get; }
    public string CorpusId { get; }

    /// <summary>The one pipeline that verifies this corpus against its sources; it lives exactly as long as the corpus does.</summary>
    public IngestionPipeline Pipeline => _pipeline;

    public SourceRepository Sources => Index.Sources;
    public UnitRepository Units => Index.Units;
    public MetaRepository Meta => Index.Meta;
    public EmbeddingRepository Embeddings => Index.Embeddings;
    public TextErasure Erasure => Index.Erasure;
    public SourceKeyFormatter Keys { get; }

    /// <summary>Begins a unit of work over this corpus; without a commit it changes nothing.</summary>
    public CorpusTransaction BeginImmediate() => Index.BeginImmediate();
}
