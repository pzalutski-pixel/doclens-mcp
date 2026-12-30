namespace DocLensMcp.Configuration;

internal enum SyncMode { Strict, Manual }

/// <summary>Where vectors come from: a local model, an OpenAI-compatible endpoint, or nowhere.</summary>
internal enum EmbeddingsMode { Local, Endpoint, Off }

/// <summary>Whether a local cross-encoder rescores the merged candidates.</summary>
internal enum RerankMode { Off, Local }

/// <summary>
/// Every DOCLENS_* setting, read once from the environment or injected by a test; tests never mutate the
/// process environment, which parallel test classes share. <see cref="SettingParsers"/> reads each value.
/// </summary>
internal sealed record DocLensConfig
{
    public string? CorpusPath { get; init; }

    /// <summary>
    /// Which files under a corpus directory are documents: a file no glob claims is not in the corpus, and a
    /// claimed file with no format is reported rather than skipped. Derived from
    /// <see cref="DocumentExtensions.Known"/>, so the documented default and the connector's extension table agree.
    /// </summary>
    public static IReadOnlyList<string> DefaultIncludeGlobs { get; } =
        DocumentExtensions.Known.Select(e => DocumentExtensions.GlobFor(e.Extension)).ToArray();

    /// <summary>
    /// What a corpus leaves out by default: dot-directories, which hold tools' state rather than prose, and
    /// common build output directories. It is a list, not code, so a user who empties it gets their
    /// dot-directories indexed.
    /// </summary>
    public static IReadOnlyList<string> DefaultExcludeGlobs { get; } = new[]
    {
        "**/.*/**", "**/node_modules/**", "**/bin/**", "**/obj/**",
        "**/target/**", "**/dist/**", "**/build/**", "**/out/**"
    };

    /// <summary>DOCLENS_INCLUDE: comma-separated globs; the default list when unset.</summary>
    public IReadOnlyList<string> IncludeGlobs { get; init; } = DefaultIncludeGlobs;

    /// <summary>DOCLENS_EXCLUDE: comma-separated globs taken back out of the include list; the default list when unset.</summary>
    public IReadOnlyList<string> ExcludeGlobs { get; init; } = DefaultExcludeGlobs;

    /// <summary>
    /// The most one source file may be. A file this large is a generated dump or a mistake, not prose, and
    /// reading it would hold it in memory twice inside a tool call somebody is waiting on.
    /// </summary>
    public const long DefaultMaxFileBytes = 16L * 1024 * 1024;

    /// <summary>DOCLENS_MAX_FILE_BYTES: the size past which a file is left out of the listing and said to be.</summary>
    public long MaxFileBytes { get; init; } = DefaultMaxFileBytes;

    public string? DataDir { get; init; }
    public SyncMode Sync { get; init; } = SyncMode.Strict;
    public int TimeoutSeconds { get; init; } = 30;

    /// <summary>DOCLENS_LOAD_TIMEOUT_SECONDS: the bound on load_corpus and the startup load, whose first read of a corpus reads every document.</summary>
    public int LoadTimeoutSeconds { get; init; } = DefaultLoadTimeoutSeconds;

    public const int DefaultLoadTimeoutSeconds = 600;
    public string LogLevel { get; init; } = "Information";
    public bool AbsolutePaths { get; init; }
    public int MaxResults { get; init; } = 50;

    /// <summary>DOCLENS_EMBEDDINGS: a local model (the default), an OpenAI-compatible endpoint, or no vectors.</summary>
    public EmbeddingsMode Embeddings { get; init; } = EmbeddingsMode.Local;

    /// <summary>DOCLENS_EMBED_MODEL as written: the endpoint's model for <see cref="EmbeddingsMode.Endpoint"/>.</summary>
    public string? EmbedModel { get; init; }

    /// <summary>The local embedding model: the profile DOCLENS_EMBED_MODEL names, or the default one.</summary>
    public ModelProfile EmbedProfile { get; init; } = ModelProfiles.DefaultOf(ModelKind.Embedding);

    /// <summary>DOCLENS_EMBED_ENDPOINT: the OpenAI-compatible server for <see cref="EmbeddingsMode.Endpoint"/>.</summary>
    public string? EmbedEndpoint { get; init; }

    /// <summary>DOCLENS_EMBED_API_KEY: the bearer token sent to that endpoint, if it wants one.</summary>
    public string? EmbedApiKey { get; init; }

    /// <summary>DOCLENS_RERANK: off (the default) or a local reranker.</summary>
    public RerankMode Rerank { get; init; } = RerankMode.Off;

    /// <summary>The local reranker: the profile DOCLENS_RERANK_MODEL names, or the default one.</summary>
    public ModelProfile RerankProfile { get; init; } = ModelProfiles.DefaultOf(ModelKind.Reranker);

    /// <summary>DOCLENS_MODEL_DIR: a folder that already holds the model files, which doclens then never downloads.</summary>
    public string? ModelDir { get; init; }

    /// <summary>DOCLENS_EMBED_THREADS: the CPU threads one model works with; half the processors, at most eight, when unset.</summary>
    public int EmbedThreads { get; init; } = DefaultEmbedThreads;

    public static int DefaultEmbedThreads => Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>
    /// DOCLENS_ONE_SERVER_PER_CLIENT: on (the default), of two servers of a corpus started by the same process and set to
    /// list the same files the newer asks the older to stop; off, this server asks no other to stop and keeps running
    /// beside a newer one, for a host that runs several sessions from one process.
    /// </summary>
    public bool OneServerPerClient { get; init; } = true;

    /// <summary>The build of doclens reading the corpus, never a setting; a document this build could not parse is read again by another build.</summary>
    public string Build { get; init; } = BuildIdentity.Current;

    /// <summary>DOCLENS_SEARCH_WEIGHTS: the ranked lists a search merges and the weight of each; every list at 1 when unset.</summary>
    public SearchWeights Search { get; init; } = SearchWeights.Default;

    /// <summary>DOCLENS_KEYWORD_WEIGHTS: the weight keyword search gives a match in a piece's text, title and heading path.</summary>
    public KeywordWeights Keyword { get; init; } = KeywordWeights.Default;

    /// <summary>
    /// Every setting whose configured value could not be used, one line each. The server falls back rather
    /// than refusing to start over a typo, but never silently: it logs each at Warning on startup, and
    /// health_check repeats them as reasons.
    /// </summary>
    public IReadOnlyList<string> ConfigWarnings { get; init; } = Array.Empty<string>();

    /// <summary>The settings that decide which files are documents, and so what an answer can contain.</summary>
    public static IReadOnlyList<string> CorpusShapingSettings { get; } =
        new[] { "DOCLENS_INCLUDE", "DOCLENS_EXCLUDE", "DOCLENS_MAX_FILE_BYTES" };

    /// <summary>
    /// The warnings about those settings, the only ones that qualify an answer: a
    /// file left out by a setting nobody could read may hold the missing answer.
    /// </summary>
    public IEnumerable<string> CorpusConfigWarnings =>
        ConfigWarnings.Where(w => CorpusShapingSettings.Any(s => w.StartsWith(s + "=", StringComparison.Ordinal)));

    public static DocLensConfig FromEnvironment() => Read(EnvironmentConfig.Get);

    /// <summary>
    /// Reads the settings from any source; <paramref name="get"/> has EnvironmentConfig.Get's contract, so a
    /// missing or blank value arrives as null. Tests use it to prove a bad value becomes a stated warning
    /// without mutating the process environment.
    /// </summary>
    internal static DocLensConfig Read(Func<string, string?> get)
    {
        var warnings = new List<string>();
        var embeddings = ModelSettings.ParseEmbeddingsMode(get("DOCLENS_EMBEDDINGS"), warnings);
        return new DocLensConfig
        {
            CorpusPath = get("DOCLENS_CORPUS_PATH"),
            IncludeGlobs = SettingParsers.ParseGlobs(get("DOCLENS_INCLUDE"), "DOCLENS_INCLUDE", DefaultIncludeGlobs, warnings),
            ExcludeGlobs = SettingParsers.ParseGlobs(get("DOCLENS_EXCLUDE"), "DOCLENS_EXCLUDE", DefaultExcludeGlobs, warnings,
                noneMeansNone: true),
            MaxFileBytes = SettingParsers.ParsePositiveLong(get("DOCLENS_MAX_FILE_BYTES"), DefaultMaxFileBytes,
                "DOCLENS_MAX_FILE_BYTES", warnings),
            DataDir = get("DOCLENS_DATA_DIR"),
            Sync = SettingParsers.ParseSyncMode(get("DOCLENS_SYNC"), warnings),
            TimeoutSeconds = SettingParsers.ParseSeconds(get("DOCLENS_TIMEOUT_SECONDS"), 30, "DOCLENS_TIMEOUT_SECONDS", warnings),
            LoadTimeoutSeconds = SettingParsers.ParseSeconds(get("DOCLENS_LOAD_TIMEOUT_SECONDS"), DefaultLoadTimeoutSeconds,
                "DOCLENS_LOAD_TIMEOUT_SECONDS", warnings),
            LogLevel = SettingParsers.ParseLogLevel(get("DOCLENS_LOG_LEVEL"), warnings),
            AbsolutePaths = SettingParsers.ParseBool(get("DOCLENS_ABSOLUTE_PATHS"), "DOCLENS_ABSOLUTE_PATHS", warnings),
            MaxResults = SettingParsers.ParsePositiveInt(get("DOCLENS_MAX_RESULTS"), 50, "DOCLENS_MAX_RESULTS", warnings),
            Embeddings = embeddings,
            EmbedModel = get("DOCLENS_EMBED_MODEL"),
            // Only a local model is a profile; for an endpoint the name is the endpoint's to know.
            EmbedProfile = embeddings == EmbeddingsMode.Local
                ? ModelSettings.ParseProfile(get("DOCLENS_EMBED_MODEL"), ModelKind.Embedding, "DOCLENS_EMBED_MODEL", warnings)
                : ModelProfiles.DefaultOf(ModelKind.Embedding),
            EmbedEndpoint = get("DOCLENS_EMBED_ENDPOINT"),
            EmbedApiKey = get("DOCLENS_EMBED_API_KEY"),
            Rerank = ModelSettings.ParseRerankMode(get("DOCLENS_RERANK"), warnings),
            RerankProfile = ModelSettings.ParseProfile(get("DOCLENS_RERANK_MODEL"), ModelKind.Reranker, "DOCLENS_RERANK_MODEL", warnings),
            Search = SearchWeights.Parse(get("DOCLENS_SEARCH_WEIGHTS"), warnings),
            Keyword = KeywordWeights.Parse(get("DOCLENS_KEYWORD_WEIGHTS"), warnings),
            ModelDir = get("DOCLENS_MODEL_DIR"),
            EmbedThreads = ModelSettings.ParseThreads(get("DOCLENS_EMBED_THREADS"), warnings),
            OneServerPerClient = SettingParsers.ParseOnOff(get("DOCLENS_ONE_SERVER_PER_CLIENT"), "DOCLENS_ONE_SERVER_PER_CLIENT",
                fallback: true, warnings),
            // A warning quotes the value it could not use, without the credential a URL in it carries.
            ConfigWarnings = warnings.ConvertAll(LogText.Redact),
        };
    }

    public string SyncName => Sync == SyncMode.Manual ? "manual" : "strict";
}
