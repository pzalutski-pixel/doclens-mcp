namespace DocLensMcp.Contracts;

// What load_corpus and health_check answer: which corpus is open, what the
// last verification cost, which models are configured and where each stands,
// and what this build can read. Property order is the wire order, as in Responses.cs.

/// <summary>The totals load_corpus, map and health_check report: of the corpus, or of the part of it map was asked for.</summary>
internal sealed record CorpusCounts(
    int Sources,
    int Units,
    int SourcesWithWarnings);

internal sealed record LoadCorpusResponse(
    string CorpusId,
    string CorpusPath,
    string IndexFile,
    string Connector,
    SyncReport? Sync,
    CorpusCounts Counts);

/// <summary>
/// The server's name, version, and the standard content types this build has a format for. That
/// list decides whether a document is read or stored with a warning, so it is reported.
/// </summary>
internal sealed record ServerSection(string Name, string? Version, IReadOnlyList<string> Formats);

internal sealed record LoadedCorpusSection(
    bool Loaded,
    string? CorpusId,
    string CorpusPath,
    // The corpus's own folder in the data directory: its indexes of every build and its vector caches, and only its.
    string DataFolder,
    // The index file this build keeps for the corpus, named for the build.
    string IndexFile,
    string Connector,
    // Documents, and folders whole, the last listing left out because exclude globs matched them, the
    // likely cause of a corpus smaller than expected.
    int ExcludedEntries,
    // What the last verification cost, in sources; null until one has run.
    LastSyncSection? LastSync,
    CorpusCounts Counts);

/// <summary>
/// What the last synchronization cost, in sources: how many were read, skipped unopened because
/// their change signal had not moved, read and found unchanged, and added, changed or removed.
/// </summary>
internal sealed record LastSyncSection(
    int Fetched,
    int Skipped,
    int ReadUnchanged,
    int Added,
    int Changed,
    int Removed);

internal sealed record UnloadedCorpusSection(bool Loaded);

internal sealed record SyncSection(string Mode, string? LastVerifiedAt, SyncReport? LastReport);

/// <summary>The embedding model and the reranker: each one's profile, file and state, and why it is off or not ready.</summary>
internal sealed record ModelsSection(ModelReport Embedding, ModelReport Reranker);

/// <summary>
/// The open corpus's vectors: the profile they are made by and its identity (null when none are made), how many
/// pieces have a vector and how many are waiting for one, and why they wait longer than embedding takes, or why no
/// vector is made at all; null when nothing holds them up.
/// </summary>
internal sealed record VectorsSection(
    string? Profile,
    string? Identity,
    int Embedded,
    int Waiting,
    string? Problem);

internal sealed record HealthResponse(
    ServerSection Server,
    object Corpus,
    SyncSection Sync,
    ModelsSection Models,
    // Null while no corpus is open.
    VectorsSection? Vectors,
    int SchemaVersion,
    int TimeoutSeconds,
    // DOCLENS_LOAD_TIMEOUT_SECONDS: the bound on load_corpus and the startup load.
    int LoadTimeoutSeconds,
    int MaxResults,
    bool AbsolutePaths);
