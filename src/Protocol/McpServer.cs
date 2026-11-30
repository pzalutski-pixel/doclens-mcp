using System.Text.Json.Nodes;
using DocLensMcp.Tools;

namespace DocLensMcp.Protocol;

/// <summary>
/// The server: wires the transport, the era negotiator and the tool dispatcher together and routes
/// each request to one of them. The JSON-RPC routing rules (a notification gets no answer, a bad id
/// is not a request, an unknown method is -32601) apply in order in one flow.
/// </summary>
internal sealed class McpServer : IDisposable
{
    private readonly DocLensConfig _config;
    private readonly ToolSet _tools;
    private readonly ToolRegistry _registry;
    private readonly SessionNegotiator _negotiator;
    private readonly ToolCallDispatcher _toolCalls;
    private readonly ILog _log;

    /// <summary>
    /// Takes every collaborator assembled by the composition root, which tests also use to build a
    /// server, so there is one place that decides what a server is made of.
    /// </summary>
    public McpServer(DocLensConfig config, ToolSet tools, ToolRegistry registry, SessionNegotiator negotiator,
        ToolCallDispatcher toolCalls, ILog log)
    {
        _config = config;
        _log = log;
        _tools = tools;
        _registry = registry;
        _negotiator = negotiator;
        _toolCalls = toolCalls;
    }

    internal ToolSet Tools => _tools;

    /// <summary>Closes the corpus the tools hold; disposing twice is disposing once.</summary>
    public void Dispose() => _tools.Dispose();

    /// <summary>The stderr severity gate, exposed here because the server's log level is what configures it.</summary>
    internal static bool ShouldLog(string messageLevel, string configuredLevel) =>
        StderrLog.ShouldLog(messageLevel, configuredLevel);

    public Task RunAsync(CancellationToken cancellationToken = default) =>
        ServeAsync((transport, stopping) => transport.RunAsync(HandleRequestAsync, stopping), cancellationToken);

    /// <summary>The same server over a given pair of streams, so the shutdown is testable without a process.</summary>
    internal Task RunAsync(TextReader reader, TextWriter writer, CancellationToken cancellationToken = default) =>
        ServeAsync((transport, stopping) => transport.RunAsync(reader, writer, HandleRequestAsync, stopping), cancellationToken);

    /// <summary>
    /// Starts, serves, and closes what was opened. The startup load runs while the server serves: it holds the corpus
    /// from before the first request is read, so initialize, ping and tools/list are answered at once and a tool call
    /// waits for the load within its own budget. The client is gone at EOF on stdin, and once the process that started
    /// the server has ended; a newer server of the corpus for the same client asks this one to stop; and
    /// <paramref name="cancellationToken"/> stops it too. On each, the call in progress is answered, a startup load still
    /// running is cut short, and everything the tools hold (the background embedding, the index's SQLite connection and
    /// its lock, the vector cache, the corpus's connector, the server's record) is released then rather than at process
    /// exit, which does not close a corpus another process may want next.
    /// </summary>
    private async Task ServeAsync(Func<StdioTransport, CancellationToken, Task> serve, CancellationToken cancellationToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _tools.Stopping);
        var loading = Task.CompletedTask;
        try
        {
            _log.Info($"doclens {SessionNegotiator.ServerVersion} starting (sync={_config.SyncName})");
            foreach (var warning in _config.ConfigWarnings)
                _log.Warn(warning);
            _tools.Watch();
            loading = AutoLoadCorpusAsync(stopping.Token);
            await serve(new StdioTransport(_log), stopping.Token);
            if (cancellationToken.IsCancellationRequested)
                _log.Info("Cancelled, shutting down");
        }
        finally
        {
            // The load holds the corpus, so it ends before anything the tools hold is closed.
            var cutShort = !loading.IsCompleted;
            await stopping.CancelAsync();
            try
            {
                await loading;
            }
            catch (OperationCanceledException)
            {
                // The stop itself, which ended the load.
            }
            catch (Exception ex)
            {
                _log.Error($"The startup load failed: {LogText.Redact(ex.ToString())}");
            }
            if (cutShort)
                _log.Info("Stopped during the startup load, shutting down");
            _tools.Dispose();
        }
    }

    // DOCLENS_CORPUS_PATH loads at startup, so a client that never calls
    // load_corpus still gets answers. A failure is a warning, not a fatal
    // error: the server serves with no corpus and health_check states the
    // reason. The load holds the corpus turn from before this returns.
    internal async Task AutoLoadCorpusAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_config.CorpusPath))
            return;
        // A corpus path may be a URL a user typed, which can carry a credential in its userinfo.
        _log.Info($"Auto-loading corpus: {LogText.Redact(_config.CorpusPath)}");
        var problem = await _tools.AutoLoadAsync(cancellationToken);
        if (problem != null)
            _log.Warn($"Failed to auto-load corpus: {LogText.Redact(problem)}");
    }

    /// <summary>One request line in, one response object out — or null for a notification.</summary>
    internal async Task<object?> HandleRequestAsync(string requestJson)
    {
        var json = JsonRpcEnvelope.ReadObject(requestJson, out var parseError);
        if (json == null)
        {
            if (parseError == null)
                return JsonRpcResponses.Error(null, JsonRpcResponses.ParseError, "Parse error");
            _log.Error($"Parse error: {parseError}");
            return JsonRpcResponses.Error(null, JsonRpcResponses.ParseError, $"Parse error: {parseError}");
        }

        // A member written twice has no single value, so nothing reads the request.
        if (JsonRpcEnvelope.FindDuplicate(requestJson) is { } twice)
        {
            if (!twice.HasId)
                return null;
            return twice.InParams
                ? JsonRpcResponses.Error(twice.Id, JsonRpcResponses.InvalidParams, $"Invalid params: '{QuotedText.Of(twice.Path)}' is written twice")
                : JsonRpcResponses.Error(twice.Id, JsonRpcResponses.InvalidRequest, $"Invalid Request: '{QuotedText.Of(twice.Path)}' is written twice");
        }

        JsonRpcRequest? request = null;
        try
        {
            if (!JsonRpcEnvelope.TryReadRequest(json, out var parsed))
            {
                return JsonRpcResponses.Error(null, JsonRpcResponses.InvalidRequest,
                    "Invalid Request: id must be a string, number, or null");
            }
            request = parsed;

            if (string.IsNullOrEmpty(request.Method))
            {
                if (request.IsNotification)
                    return null;
                return JsonRpcResponses.Error(request.Id, JsonRpcResponses.InvalidRequest,
                    "Invalid Request: missing or non-string method");
            }

            if (request.IsNotification)
            {
                _log.Debug($"Ignoring notification '{request.Method}'");
                return null;
            }

            return await RouteAsync(request);
        }
        catch (Exception ex)
        {
            _log.Error($"Error handling request: {LogText.Redact(ex.ToString())}");
            if (request is { IsNotification: true })
                return null;
            return JsonRpcResponses.Error(request?.Id, JsonRpcResponses.InternalError,
                StdioTransport.InternalErrorMessage(ex));
        }
    }

    private async Task<object> RouteAsync(JsonRpcRequest request)
    {
        var method = request.Method!; // HandleRequestAsync returns before routing when the method is absent.
        var declared = SessionNegotiator.DeclaredProtocolVersion(request.Params);
        if (!SessionNegotiator.IsModern(declared, method))
            return await LegacyAsync(request, method);

        var version = declared ?? SessionNegotiator.ModernProtocolVersion;
        if (version != SessionNegotiator.ModernProtocolVersion)
        {
            return SessionNegotiator.UnsupportedProtocolVersion(request.Id, version);
        }

        return method switch
        {
            "server/discover" => JsonRpcResponses.Success(request.Id, SessionNegotiator.Modernize(_negotiator.DiscoverResult())),
            "tools/list" => JsonRpcResponses.Success(request.Id, SessionNegotiator.Modernize(_registry.ToolsListResult(), cacheable: true)),
            "tools/call" => await ToolCallAsync(request, modern: true),
            _ => JsonRpcResponses.Error(request.Id, JsonRpcResponses.MethodNotFound, $"Method not found: {QuotedText.Of(method)}")
        };
    }

    private async Task<object> LegacyAsync(JsonRpcRequest request, string method) => method switch
    {
        "initialize" => JsonRpcResponses.Success(request.Id, _negotiator.InitializeResult(request.Params)),
        "ping" => JsonRpcResponses.Success(request.Id, new JsonObject()),
        "tools/list" => JsonRpcResponses.Success(request.Id, _registry.ToolsListResult()),
        "tools/call" => await ToolCallAsync(request, modern: false),
        _ => JsonRpcResponses.Error(request.Id, JsonRpcResponses.MethodNotFound, $"Method not found: {QuotedText.Of(method)}")
    };

    private async Task<object> ToolCallAsync(JsonRpcRequest request, bool modern)
    {
        var outcome = await _toolCalls.ExecuteAsync(request.Params);
        if (outcome.RpcError != null)
            return JsonRpcResponses.WithError(request.Id, outcome.RpcError);
        var result = outcome.Result ?? new JsonObject();
        return JsonRpcResponses.Success(request.Id, modern ? SessionNegotiator.Modernize(result) : result);
    }
}
