namespace DocLensMcp.Storage;

/// <summary>
/// One open corpus as its readers and writers see it: a repository per table group, the formatter that turns stored
/// ids into the addresses an agent sees, and a unit of work. Ingestion and the query side take this rather than a
/// session that also carries configuration, a clock and a log.
/// </summary>
internal interface ICorpusContext
{
    /// <summary>The stable id this corpus is indexed under; the index file is named for it.</summary>
    string CorpusId { get; }

    /// <summary>Where the documents came from: a directory on this machine.</summary>
    string CorpusPath { get; }

    SourceRepository Sources { get; }

    UnitRepository Units { get; }

    MetaRepository Meta { get; }

    /// <summary>The pieces as the embedding worker reads them, and its leases.</summary>
    EmbeddingRepository Embeddings { get; }

    /// <summary>What takes the text a sync deleted or replaced out of the index's files.</summary>
    TextErasure Erasure { get; }

    SourceKeyFormatter Keys { get; }

    /// <summary>A unit of work over this corpus; without a commit, nothing happened.</summary>
    CorpusTransaction BeginImmediate();
}
