namespace DocLensMcp.Eval;

/// <summary>
/// One configuration an eval scores: a name for its report and baseline, the DOCLENS_* settings it sets in place of the
/// ones the command runs under, and the change it then makes to the configuration those read as. Each one is composed,
/// indexed and asked on its own.
/// </summary>
internal sealed record EvalConfiguration(string Name, IReadOnlyDictionary<string, string> Settings,
    Func<DocLensConfig, DocLensConfig> Configure)
{
    /// <summary>A configuration that sets no setting of its own and changes the one it is read as.</summary>
    public EvalConfiguration(string name, Func<DocLensConfig, DocLensConfig> configure)
        : this(name, new Dictionary<string, string>(StringComparer.Ordinal), configure)
    {
    }

    /// <summary>
    /// What it runs under: <paramref name="settings"/>, with its own settings in their place, read and then changed. A blank
    /// setting of its own is unset, as a blank variable is.
    /// </summary>
    public DocLensConfig Read(Func<string, string?> settings) =>
        Configure(DocLensConfig.Read(name => Settings.TryGetValue(name, out var own)
            ? string.IsNullOrWhiteSpace(own) ? null : own
            : settings(name)));
}

/// <summary>
/// The configurations an eval scores, in the order it runs and reports them, lightest first, since the
/// process's peak working set only ever grows. Each but <see cref="HybridRerank"/> runs with reranking off.
/// </summary>
internal static class EvalConfigurations
{
    /// <summary>Keyword search over the pieces alone, the words as written.</summary>
    public static readonly EvalConfiguration Keyword = new("keyword",
        config => config with { Search = new SearchWeights(1, 0, 0), Rerank = RerankMode.Off });

    /// <summary>Keyword search merged with the fuzzy list that corrects misspelled words, at their configured weights.</summary>
    public static readonly EvalConfiguration Fuzzy = new("fuzzy",
        config => config with { Search = config.Search with { Vector = 0 }, Rerank = RerankMode.Off });

    /// <summary>The vector list alone: the pieces nearest the question by the embedding model.</summary>
    public static readonly EvalConfiguration Vector = new("vector",
        config => config with { Search = new SearchWeights(0, 0, 1), Rerank = RerankMode.Off });

    /// <summary>Every list at its configured weight, as the server runs when a model is configured.</summary>
    public static readonly EvalConfiguration Hybrid = new("hybrid", config => config with { Rerank = RerankMode.Off });

    /// <summary>Every list at its configured weight, then the configured reranker over the first merged pieces.</summary>
    public static readonly EvalConfiguration HybridRerank = new("hybrid+rerank", config => config with { Rerank = RerankMode.Local });

    public static readonly IReadOnlyList<EvalConfiguration> All = new[] { Keyword, Fuzzy, Vector, Hybrid, HybridRerank };
}
