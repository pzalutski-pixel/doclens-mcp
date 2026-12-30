using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Eval;
using DocLensMcp.Ingestion;
using DocLensMcp.Protocol;
using DocLensMcp.Providers;
using DocLensMcp.Storage;
using DocLensMcp.Tools;

namespace DocLensMcp;

/// <summary>
/// What one composition produced. <see cref="Tools"/> is what the server runs; the other members are
/// collaborators a test or the eval reads directly rather than over the wire. The shipped request path
/// reads none of them, so a member neither uses, such as the catalog, does not belong here.
/// </summary>
internal sealed record ComposedTools(
    ToolSet Tools,
    ICorpusContextProvider Corpus,
    SyncGate Sync,
    CompletenessPolicy Completeness,
    CorpusUnits Units,
    EmbeddingWorker Embeddings,
    SearchModels Models);

/// <summary>
/// The one place that constructs anything: every service, query and operation, the tool set and the
/// server. What doclens is made of, and what each part depends on, reads in one file. It only wires; it
/// decides nothing.
/// </summary>
internal static class Composition
{
    /// <summary>
    /// The server <c>Program</c> runs: stderr logging, the system's clock, the connectors this build
    /// ships. One <see cref="TimeProvider"/> stamps answers and bounds calls and loads.
    /// </summary>
    public static McpServer Build(DocLensConfig config)
    {
        var time = TimeProvider.System;
        var log = new StderrLog(config.LogLevel, time.GetUtcNow, Console.Error);
        var composed = Compose(config, connectorFactory: null, time, log);
        return Server(config, composed.Tools, TimeSpan.FromSeconds(config.TimeoutSeconds), time, log);
    }

    /// <summary>
    /// The eval command: the server's own composition for each configuration it scores, read from the DOCLENS_*
    /// <paramref name="settings"/> with the configuration's own in their place, on the system's clock and logging
    /// nothing, each run's index in a new directory under <paramref name="workRoot"/> unless the command names one to
    /// keep, and the model files where the server under those settings reads them.
    /// </summary>
    public static EvalCommand Evaluation(Func<string, string?> settings, string workRoot)
    {
        var time = TimeProvider.System;
        var models = DataDirectory.ModelsFolder(DataDirectory.Resolve(DocLensConfig.Read(settings).DataDir));
        var runner = new EvalRunner(settings, workRoot, time, configured => Compose(configured, connectorFactory: null, time,
            NullLog.Instance, providerSet: Providers(configured, time, NullLog.Instance, models).Providers));
        return new EvalCommand(runner, EvalConfigurations.All, settings);
    }

    /// <summary>
    /// The models command: the server's model providers, on the system's clock, logging to stderr, so the
    /// files it fetches and checks are the ones the server then loads.
    /// </summary>
    public static ModelsCommand Models(DocLensConfig config)
    {
        var time = TimeProvider.System;
        var log = new StderrLog(config.LogLevel, time.GetUtcNow, Console.Error);
        var (store, providers) = Providers(config, time, log);
        return new ModelsCommand(config, providers, store, time);
    }

    /// <summary>
    /// The same composition with the seams a test supplies, each a test implementation of a production
    /// interface: connector, clock, log, formats, a wrapper that replaces each operation, the model
    /// providers and the processes the server tells apart. Nothing in a production type exists for a test.
    /// </summary>
    public static ComposedTools ForTests(DocLensConfig config, Func<string, ISourceConnector>? connectorFactory = null,
        TimeProvider? time = null, ILog? log = null, IReadOnlyList<IDocumentFormat>? formats = null,
        Func<IToolOperation, IToolOperation>? operation = null, ProviderSet? providers = null, IProcessTable? processes = null) =>
        Compose(config, connectorFactory, time ?? TimeProvider.System, log ?? NullLog.Instance, formats, operation, providers, processes);

    /// <summary>
    /// A server over an already-composed tool set, with the call timeout and clock a test chooses, so
    /// a test can run a call out of time by advancing its own clock.
    /// </summary>
    public static McpServer ServerForTests(DocLensConfig config, ToolSet? tools = null, TimeSpan? toolCallTimeout = null,
        TimeProvider? time = null, ILog? log = null)
    {
        var clock = time ?? TimeProvider.System;
        var effectiveLog = log ?? new StderrLog(config.LogLevel, clock.GetUtcNow, Console.Error);
        var set = tools ?? Compose(config, connectorFactory: null, clock, effectiveLog).Tools;
        return Server(config, set, toolCallTimeout ?? TimeSpan.FromSeconds(config.TimeoutSeconds), clock, effectiveLog);
    }

    /// <summary>The three standard formats doclens reads, in the order health_check reports them.</summary>
    public static FormatRegistry Formats() =>
        new(new IDocumentFormat[] { new MarkdownFormat(), new PlainTextFormat(), new HtmlFormat() });

    /// <summary>The connectors doclens ships with: the file system.</summary>
    public static ConnectorRegistry Connectors() =>
        new(new IConnectorFactory[] { new FileSystemConnectorFactory() });

    /// <summary>
    /// The model providers the configuration names, over one HTTP client and one store of model files in
    /// <paramref name="models"/>, the data directory's models folder unless given, or in DOCLENS_MODEL_DIR. Nothing is
    /// downloaded, loaded or created here.
    /// </summary>
    private static (ModelStore Store, ProviderSet Providers) Providers(DocLensConfig config, TimeProvider time, ILog log,
        string? models = null)
    {
        var http = ModelDownload.Client();
        var store = new ModelStore(config.ModelDir, models ?? DataDirectory.ModelsFolder(DataDirectory.Resolve(config.DataDir)),
            new ModelDownload(http, time));
        var runtime = new LlamaRuntime(store, config.EmbedThreads, log);
        var (embedder, embedderOff) = ProviderSet.Embedding(config, runtime, http, time, log);
        var (reranker, rerankerOff) = ProviderSet.Reranking(config, runtime);
        // The set closes, in order, the providers, the models they loaded, the store and the client.
        var owned = new[] { embedder as IDisposable, reranker as IDisposable, runtime, store, http }.OfType<IDisposable>().ToList();
        return (store, new ProviderSet(embedder, embedderOff, reranker, rerankerOff, owned));
    }

    private static McpServer Server(DocLensConfig config, ToolSet tools, TimeSpan toolCallTimeout, TimeProvider time, ILog log)
    {
        var registry = new ToolRegistry(tools.Operations);
        var dispatcher = new ToolCallDispatcher(registry, tools, log, toolCallTimeout, TimeSpan.FromSeconds(config.LoadTimeoutSeconds), time);
        return new McpServer(config, tools, registry, new SessionNegotiator(config), dispatcher, log);
    }

    /// <summary>The one wiring.</summary>
    private static ComposedTools Compose(DocLensConfig config, Func<string, ISourceConnector>? connectorFactory, TimeProvider time,
        ILog log, IReadOnlyList<IDocumentFormat>? formatList = null, Func<IToolOperation, IToolOperation>? wrapOperation = null,
        ProviderSet? providerSet = null, IProcessTable? processTable = null)
    {
        var formats = formatList == null ? Formats() : new FormatRegistry(formatList);
        var connectors = Connectors();
        // The registry picks the connector for a corpus path once per load; a test supplies its own factory instead.
        var factory = connectorFactory ?? (path => connectors.Create(SourceSpecParser.Parse(path), ConnectorSettings.From(config, log)));

        // The slot that says which corpus is open. Everything below reads it and only the catalog
        // writes it, so a load_corpus that switches corpora changes what all of these answer from.
        var corpus = new CorpusContextHolder();
        var statistics = new CorpusStatistics(corpus);
        // The model providers: a load sizes pieces and embeds with them, health_check reports them, and the tool set closes them.
        var providers = providerSet ?? Providers(config, time, log).Providers;
        // The one turn at the open corpus, which every tool call, the startup load and the embedding worker hold.
        var turn = new CorpusTurn();
        var embeddings = new EmbeddingWorker(corpus, turn, providers, time, log);
        var sync = new SyncGate(corpus, turn, embeddings, config);
        var completeness = new CompletenessPolicy(corpus, sync, embeddings, formats, config);
        // The record the server keeps in its corpus's folder, the one server per corpus each client keeps, and the watch for
        // a stop request and for the process that started the server.
        var guard = new ServerGuard(processTable ?? new ProcessTable(), time, config, log);
        var opener = new CorpusOpener(providers, factory, connectors.WhatACorpusPathMayBe, formats, time, config, log);
        var catalog = new CorpusCatalog(corpus, opener, sync, turn, embeddings, guard, statistics, time, config, log);
        // Search merges its keyword lists with the vector list and reranks within its time box on the one clock.
        var search = new SearchService(corpus, config.Search, config.Keyword, new VectorList(corpus, providers),
            new SearchRerank(corpus, providers, time));

        var scopes = new ScopeResolver(corpus);
        var operations = new IToolOperation[]
        {
            new MapOperation(sync, completeness, new CorpusMap(corpus, statistics, config), scopes),
            new SearchOperation(sync, completeness, search, scopes, config.MaxResults),
            new LoadCorpusOperation(sync, completeness, catalog),
            new GetOperation(sync, completeness, new ContentResolver(corpus, config.MaxResults)),
            new HealthCheckOperation(sync, completeness, new HealthReport(corpus, sync, statistics, providers, embeddings, formats, config))
        };

        var composed = wrapOperation == null ? operations : operations.Select(wrapOperation).ToArray();
        return new ComposedTools(new ToolSet(composed, catalog, guard, providers), corpus, sync, completeness, new CorpusUnits(corpus),
            embeddings, new SearchModels(providers));
    }
}
