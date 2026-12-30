using System.Reflection;
using System.Text.Json.Nodes;

namespace DocLensMcp.Tests;

/// <summary>
/// Drives the tool operations at unit level: one composition and a method per tool taking the
/// arguments the tool declares, like a client's tools/call without the JSON-RPC envelope that
/// <c>Mcp/*</c> covers. It is built by <c>Composition.ForTests</c>, so a test drives what the server runs.
/// </summary>
internal sealed class TestTools : IDisposable
{
    public TestTools(DocLensConfig config, Func<DateTimeOffset>? clock = null,
        Func<string, ISourceConnector>? connectorFactory = null, ILog? log = null,
        IReadOnlyList<IDocumentFormat>? formats = null, Func<IToolOperation, IToolOperation>? operation = null,
        TimeProvider? time = null)
        : this(Composition.ForTests(config, connectorFactory, time ?? (clock == null ? null : new ClockTime(clock)), log, formats, operation))
    {
    }

    public TestTools(ComposedTools composed)
    {
        Composed = composed;
    }

    public ComposedTools Composed { get; }

    public ToolSet ToolSet => Composed.Tools;

    /// <summary>The open corpus: the repositories, the store and the unit of work a test reads.</summary>
    public OpenedCorpus Corpus => Composed.Corpus.Current!;

    /// <summary>
    /// The open index's store, for a test that reads or plants rows directly. Nothing above Storage
    /// can reach it; tests reach past that on purpose, here and only here.
    /// </summary>
    public CorpusStore Store =>
        (CorpusStore)typeof(CorpusIndex).GetField("_store", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Corpus.Index)!;

    public bool IsLoaded => Composed.Corpus.Current != null;

    public SyncReport? LastSyncReport => Composed.Sync.LastSyncReport;

    public CompletenessPolicy Completeness => Composed.Completeness;

    // ---- one method per tool ----------------------------------------------

    public Task<ToolResult> LoadCorpusAsync(string corpusPath, string? corpusId, CancellationToken cancellationToken,
        bool? force = null) =>
        Call("load_corpus",
            new JsonObject { ["corpusPath"] = corpusPath, ["corpusId"] = corpusId, ["force"] = force },
            cancellationToken);

    public Task<ToolResult> MapAsync(CancellationToken cancellationToken) => MapAsync("full", null, cancellationToken);

    public Task<ToolResult> MapAsync(string detail, int? limit, CancellationToken cancellationToken) =>
        MapAsync(detail, limit, null, cancellationToken);

    public Task<ToolResult> MapAsync(string detail, int? limit, string? cursor, CancellationToken cancellationToken) =>
        Call("map", new JsonObject { ["detail"] = detail, ["limit"] = limit, ["cursor"] = cursor }, cancellationToken);

    public Task<ToolResult> SearchAsync(string query, int? limit, string? cursor, CancellationToken cancellationToken, string? path = null) =>
        Call("search", new JsonObject { ["query"] = query, ["path"] = path, ["limit"] = limit, ["cursor"] = cursor }, cancellationToken);

    public Task<ToolResult> GetAsync(string key, int? maxChars, CancellationToken cancellationToken) =>
        Call("get", new JsonObject { ["key"] = key, ["maxChars"] = maxChars }, cancellationToken);

    public Task<ToolResult> GetHealthCheckAsync(CancellationToken cancellationToken) =>
        Call("health_check", new JsonObject(), cancellationToken);

    public void Dispose() => ToolSet.Dispose();

    /// <summary>One call under a budget that never runs out; only the test's token ends it.</summary>
    private async Task<ToolResult> Call(string name, JsonObject arguments, CancellationToken cancellationToken)
    {
        // A null argument is an absent argument, exactly as a client would omit it.
        foreach (var key in arguments.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList())
            arguments.Remove(key);
        var operation = ToolSet.Operations.First(o => o.Definition.Name == name);
        using var budget = new CallBudget(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan, TimeProvider.System, cancellationToken);
        return await operation.ExecuteAsync(new ToolArguments(arguments, name), budget);
    }
}
