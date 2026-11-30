using System.Text.Json.Nodes;

namespace DocLensMcp.Protocol;

/// <summary>
/// The two response shapes JSON-RPC 2.0 §5 allows, and the standard codes. Anonymous objects keep
/// the wire order jsonrpc, id, then result or error. An error's message is cut to prose length,
/// since it may quote a long bad argument.
/// </summary>
internal static class JsonRpcResponses
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public static object Success(RequestId? id, JsonObject result) => new { jsonrpc = "2.0", id, result };

    /// <summary>A protocol-level error, with the optional <c>data</c> member JSON-RPC 2.0 §5.1 allows.</summary>
    public static object Error(RequestId? id, int code, string message, object? data = null) =>
        new { jsonrpc = "2.0", id, error = new { code, message = QuotedText.Of(message, QuotedText.Prose), data } };

    /// <summary>An error whose body a caller already built (the dispatcher's bad-params body carries no <c>data</c>).</summary>
    public static object WithError(RequestId? id, object error) => new { jsonrpc = "2.0", id, error };

    public static object InvalidParamsBody(string message) => new { code = InvalidParams, message = QuotedText.Of(message, QuotedText.Prose) };
}
