namespace DocLensMcp.Configuration;

/// <summary>Environment-variable lookup; empty strings read as unset.</summary>
internal static class EnvironmentConfig
{
    /// <summary>
    /// Every DOCLENS_* variable the server reads, in the order the manifest and the README list them.
    /// <see cref="Get"/> refuses any other name, and <c>ManifestTests</c> compares this list with
    /// server.json and the README configuration table.
    /// </summary>
    public static readonly string[] Names =
    {
        "DOCLENS_CORPUS_PATH",
        "DOCLENS_INCLUDE",
        "DOCLENS_EXCLUDE",
        "DOCLENS_MAX_FILE_BYTES",
        "DOCLENS_DATA_DIR",
        "DOCLENS_SYNC",
        "DOCLENS_TIMEOUT_SECONDS",
        "DOCLENS_LOAD_TIMEOUT_SECONDS",
        "DOCLENS_LOG_LEVEL",
        "DOCLENS_ABSOLUTE_PATHS",
        "DOCLENS_MAX_RESULTS",
        "DOCLENS_EMBEDDINGS",
        "DOCLENS_EMBED_MODEL",
        "DOCLENS_EMBED_ENDPOINT",
        "DOCLENS_EMBED_API_KEY",
        "DOCLENS_RERANK",
        "DOCLENS_RERANK_MODEL",
        "DOCLENS_SEARCH_WEIGHTS",
        "DOCLENS_KEYWORD_WEIGHTS",
        "DOCLENS_MODEL_DIR",
        "DOCLENS_EMBED_THREADS",
        "DOCLENS_ONE_SERVER_PER_CLIENT",
    };

    public static string? Get(string name)
    {
        // A setting nobody declared is a programming error, not a missing value:
        // it would be read at runtime and documented nowhere.
        if (Array.IndexOf(Names, name) < 0)
            throw new ArgumentOutOfRangeException(nameof(name), name, "Undeclared setting; add it to EnvironmentConfig.Names.");
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
