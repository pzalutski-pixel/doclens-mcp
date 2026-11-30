namespace DocLensMcp.Configuration;

/// <summary>
/// How the model settings are read, in the manner of <see cref="SettingParsers"/>: each value that cannot be used is
/// a warning naming what was used instead.
/// </summary>
internal static class ModelSettings
{
    /// <summary>DOCLENS_EMBEDDINGS: local, endpoint or off, matched without case; unset or unknown is local.</summary>
    internal static EmbeddingsMode ParseEmbeddingsMode(string? configured, List<string> warnings) =>
        Word(configured, "DOCLENS_EMBEDDINGS", EmbeddingsMode.Local, warnings,
            ("local", EmbeddingsMode.Local), ("endpoint", EmbeddingsMode.Endpoint), ("off", EmbeddingsMode.Off));

    /// <summary>DOCLENS_RERANK: off or local, matched without case; unset or unknown is off.</summary>
    internal static RerankMode ParseRerankMode(string? configured, List<string> warnings) =>
        Word(configured, "DOCLENS_RERANK", RerankMode.Off, warnings, ("off", RerankMode.Off), ("local", RerankMode.Local));

    /// <summary>The profile of <paramref name="kind"/> a setting names; unset or unknown is the kind's default.</summary>
    internal static ModelProfile ParseProfile(string? configured, ModelKind kind, string name, List<string> warnings)
    {
        var fallback = ModelProfiles.DefaultOf(kind);
        if (configured == null)
            return fallback;
        if (ModelProfiles.Named(kind, configured) is { } named)
            return named;
        warnings.Add($"{name}='{configured}' is not one of {string.Join(", ", ModelProfiles.OfKind(kind).Select(p => p.Name))}; "
            + $"using {fallback.Name}");
        return fallback;
    }

    /// <summary>
    /// DOCLENS_EMBED_THREADS: a positive count, at most the processors this machine has, since a thread more than
    /// there are processors only waits for one.
    /// </summary>
    internal static int ParseThreads(string? configured, List<string> warnings)
    {
        var threads = SettingParsers.ParsePositiveInt(configured, DocLensConfig.DefaultEmbedThreads, "DOCLENS_EMBED_THREADS", warnings);
        if (threads <= Environment.ProcessorCount)
            return threads;
        warnings.Add($"DOCLENS_EMBED_THREADS='{configured}' is more than the {Environment.ProcessorCount} processors here; "
            + $"using {Environment.ProcessorCount}");
        return Environment.ProcessorCount;
    }

    /// <summary>One of <paramref name="words"/>, matched without case; anything else is <paramref name="fallback"/>, and said to be.</summary>
    private static T Word<T>(string? configured, string name, T fallback, List<string> warnings, params (string Word, T Value)[] words)
        where T : struct, Enum
    {
        if (configured == null)
            return fallback;
        foreach (var (word, value) in words)
        {
            if (string.Equals(configured.Trim(), word, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        var used = words.First(w => w.Value.Equals(fallback)).Word;
        warnings.Add($"{name}='{configured}' is not one of {string.Join(", ", words.Select(w => w.Word))}; using {used}");
        return fallback;
    }
}
