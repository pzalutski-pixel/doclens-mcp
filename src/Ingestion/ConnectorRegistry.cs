namespace DocLensMcp.Ingestion;

/// <summary>
/// How one scheme becomes a connector. A factory answers for the specs it can
/// serve, so adding a source system is a new factory in the registry's list and
/// nothing else: no caller sniffs a corpus path to decide what it is.
/// </summary>
internal interface IConnectorFactory
{
    string Scheme { get; }

    /// <summary>
    /// The corpus paths this factory reads, as a clause of the registry's one sentence ("a directory"
    /// for the file system's), so the registry names no source system itself.
    /// </summary>
    string Describes { get; }

    bool CanHandle(SourceSpec spec);

    ISourceConnector Create(SourceSpec spec, ConnectorSettings settings);
}

/// <summary>
/// The connectors this build has, asked in order; the first factory that can serve a spec serves it.
/// A spec nobody claims is refused by name, with what a corpus may be, so a corpus path never
/// silently does nothing.
/// </summary>
internal sealed class ConnectorRegistry
{
    private readonly IReadOnlyList<IConnectorFactory> _factories;

    public ConnectorRegistry(IReadOnlyList<IConnectorFactory> factories)
    {
        _factories = factories;
    }

    /// <summary>
    /// What a corpus path may be, in one sentence composed from what each registered factory reads.
    /// Every message that must say so (a URL no factory claims, a missing directory, a path the
    /// platform will not resolve) uses this one, so they cannot disagree about what this build reads.
    /// </summary>
    public string WhatACorpusPathMayBe => $"A corpus is {string.Join(", or ", _factories.Select(f => f.Describes))}.";

    public ISourceConnector Create(SourceSpec spec, ConnectorSettings settings)
    {
        foreach (var factory in _factories)
        {
            if (factory.CanHandle(spec))
                return factory.Create(spec, settings);
        }
        // The refused path is quoted without the credential a URL in it may carry.
        throw new ArgumentException($"No connector reads {LogText.Redact(spec.Original)}. {WhatACorpusPathMayBe}");
    }
}
