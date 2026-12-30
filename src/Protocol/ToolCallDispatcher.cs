using System.Text.Json;
using System.Text.Json.Nodes;
using DocLensMcp.Contracts;
using DocLensMcp.Tools;

namespace DocLensMcp.Protocol;

/// <summary>
/// A tool call yields either a CallToolResult body (a tool's own failure is
/// in-band, with isError) or a JSON-RPC-level error (-32602 for bad params).
/// </summary>
internal readonly record struct ToolCallOutcome(JsonObject? Result, object? RpcError);

/// <summary>
/// Runs one <c>tools/call</c>: reads the params, dispatches under a <see cref="CallBudget"/> made for
/// the call, and turns every way a call can end into the MCP content envelope, a success stating
/// its own size in tokens. The bound is
/// DOCLENS_TIMEOUT_SECONDS, or DOCLENS_LOAD_TIMEOUT_SECONDS for the tool that opens a corpus and
/// for a call widened to a load's work; a timeout names the setting and says the next call resumes
/// the sync, or, while the startup load runs, that the call waited for it. A call that synchronizes the
/// open corpus first lets the tool set open it again for an embedding model that has arrived since,
/// under the same budget, and a call that met damage in its index is answered again from the one
/// built anew. A tool's failure is in-band so the agent still gets a code and a hint; only a
/// malformed call is a protocol error.
/// </summary>
internal sealed class ToolCallDispatcher
{
    private readonly ToolRegistry _registry;
    private readonly ToolSet _tools;
    private readonly ILog _log;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _loadTimeout;

    // The server's one clock, which the call's bound runs on; a test passes one it advances itself.
    private readonly TimeProvider _time;

    public ToolCallDispatcher(ToolRegistry registry, ToolSet tools, ILog log, TimeSpan timeout, TimeSpan loadTimeout, TimeProvider time)
    {
        _registry = registry;
        _tools = tools;
        _log = log;
        _timeout = timeout;
        _loadTimeout = loadTimeout;
        _time = time;
    }

    public async Task<ToolCallOutcome> ExecuteAsync(JsonObject? paramsNode)
    {
        var name = JsonRpcParameters.ToolName(paramsNode);
        if (string.IsNullOrEmpty(name))
            return new ToolCallOutcome(null, JsonRpcResponses.InvalidParamsBody("Invalid params: missing tool name"));
        var loads = _registry.OpensACorpus(name);
        using var budget = new CallBudget(loads ? _loadTimeout : _timeout, _loadTimeout, _time);
        try
        {
            var arguments = JsonRpcParameters.Arguments(paramsNode, name, _registry.ArgumentsOf(name));

            budget.Token.ThrowIfCancellationRequested();

            if (_registry.SynchronizesTheOpenCorpus(name))
                await _tools.CatchUpAsync(budget);
            ToolResult result;
            try
            {
                result = await _registry.DispatchAsync(name, arguments, budget);
            }
            catch (Exception) when (_tools.IndexDamaged)
            {
                await _tools.CatchUpAsync(budget);
                result = await _registry.DispatchAsync(name, arguments, budget);
            }
            return new ToolCallOutcome(Content(Written(result), !result.Success), null);
        }
        catch (InvalidToolArgumentException ex)
        {
            _log.Debug($"Invalid params: {ex.Message}");
            return new ToolCallOutcome(null, JsonRpcResponses.InvalidParamsBody(ex.Message));
        }
        catch (CorpusNotLoadedException)
        {
            return _tools.NotLoaded is { } problem
                ? ToolError(ErrorCodes.CorpusNotLoaded, $"No corpus is loaded: {problem.Message}", problem.Hint)
                : ToolError(ErrorCodes.CorpusNotLoaded, "No corpus is loaded",
                    "Call load_corpus with the corpus directory, or set DOCLENS_CORPUS_PATH.");
        }
        catch (VerificationFailedException ex)
        {
            _log.Error($"Verification failed: {LogText.Redact(ex.Message)}");
            return ToolError(ErrorCodes.VerificationFailed,
                $"Could not verify the corpus against its sources: {ex.Message}",
                "Fix the source problem and retry, or set DOCLENS_SYNC=manual to answer from the last loaded state.");
        }
        catch (OperationCanceledException) when (budget.Token.IsCancellationRequested)
        {
            // The limit that ran out, which a widening decided under the same lock cannot have moved.
            _log.Error($"Tool call '{LogText.Clip(name)}' timed out after {budget.Limit.TotalSeconds:0}s");
            // While the startup load runs it holds the corpus, so a call that ran out was waiting for it.
            if (_tools.LoadingAtStart)
            {
                return ToolError(ErrorCodes.Timeout,
                    $"Tool call '{QuotedText.Of(name)}' waited {budget.Limit.TotalSeconds:0} seconds for the corpus, which the server is still "
                    + "loading from DOCLENS_CORPUS_PATH",
                    "Call again once the startup load is done: it reads every document the index has not read yet, within "
                    + "DOCLENS_LOAD_TIMEOUT_SECONDS. Raise DOCLENS_TIMEOUT_SECONDS for a call to wait longer.");
            }
            return ToolError(ErrorCodes.Timeout,
                $"Tool call '{QuotedText.Of(name)}' exceeded the {budget.Limit.TotalSeconds:0}-second timeout",
                loads ? "Raise DOCLENS_LOAD_TIMEOUT_SECONDS: a load reads every document the index has not read yet. "
                    + "Each source is committed as it is read, so calling load_corpus again resumes where this one stopped."
                : budget.WidenedBy is { } rule ? WidenedHint(rule)
                : "Raise DOCLENS_TIMEOUT_SECONDS, or narrow the request (a smaller limit). Each source is committed as it is "
                    + "read, so the next call resumes a sync this one cut short, and load_corpus reads the rest under DOCLENS_LOAD_TIMEOUT_SECONDS; "
                    + "a source two calls in a row ran out of time on is set aside until it changes or load_corpus force reads it.");
        }
        catch (Exception ex)
        {
            _log.Error($"Error executing tool: {LogText.Redact(ex.ToString())}");
            return ToolError(ErrorCodes.InternalError,
                $"Unhandled error executing tool: {ex.Message}",
                "This is a server-side failure. Retry once; if it persists, adjust the arguments or report the message.");
        }
    }

    /// <summary>
    /// The hint for a call widened to the load's bound that still ran out: the rule that widened it,
    /// and how the work it cut short goes on.
    /// </summary>
    internal static string WidenedHint(LoadsWork rule) => "Raise DOCLENS_LOAD_TIMEOUT_SECONDS: "
        + (rule == LoadsWork.MostOfTheListing
            ? "this call read or removed more than half of the documents the listing names"
            : "this call read or removed more than 500 documents")
        + ", which is bounded as a load is. Each source is committed as it is read, so the next call, or load_corpus, resumes the sync.";

    /// <summary>
    /// A tool's answer as the client reads it, a success with its size stated in its envelope. The size counts the
    /// answer it is written in, its own digits included, so the answer is counted again until the count holds; only
    /// those digits move it, so it holds within a few passes.
    /// </summary>
    private static string Written(ToolResult result)
    {
        var text = Text(result);
        if (!result.Success)
            return text;
        var tokens = 0;
        for (var pass = 0; pass < 10; pass++)
        {
            text = Text(result.Sized(tokens));
            var counted = AnswerSize.TokensOf(text.Length);
            if (counted == tokens)
                break;
            tokens = counted;
        }
        return text;
    }

    private static string Text(ToolResult result) =>
        JsonSerializer.SerializeToNode(result, Json.WireOptions)?.ToJsonString(Json.WireOptions) ?? "null";

    private static ToolCallOutcome ToolError(string code, string message, string? hint)
    {
        var envelope = ToolResult.Fail(code, message, hint);
        return new ToolCallOutcome(Content(JsonSerializer.Serialize(envelope, Json.WireOptions), isError: true), null);
    }

    private static JsonObject Content(string text, bool isError)
    {
        var node = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text })
        };
        if (isError)
            node["isError"] = true;
        return node;
    }
}
