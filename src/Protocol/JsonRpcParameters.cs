using System.Text.Json.Nodes;
using DocLensMcp.Contracts;

namespace DocLensMcp.Protocol;

/// <summary>
/// Reads a JSON-RPC <c>tools/call</c> params object: which tool, and the
/// arguments object it carries. Everything past that is typed access, which
/// lives on <see cref="ToolArguments"/> so a tool never sees the transport.
/// </summary>
internal static class JsonRpcParameters
{
    /// <summary>The tool name, or null when params carries none.</summary>
    public static string? ToolName(JsonObject? paramsNode) =>
        paramsNode?["name"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;

    /// <summary>The arguments object, which must be an object when present.</summary>
    public static ToolArguments Arguments(JsonObject? paramsNode, string toolName)
    {
        JsonObject? arguments = null;
        if (paramsNode?["arguments"] is { } node)
        {
            arguments = node as JsonObject
                ?? throw new InvalidToolArgumentException($"Parameter 'arguments' for tool '{QuotedText.Of(toolName)}' must be an object");
        }
        return new ToolArguments(arguments, toolName);
    }
}
