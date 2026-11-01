using System.Text.Json.Nodes;

namespace DocLensMcp.Contracts;

/// <summary>
/// Typed access to one tool call's arguments. Missing-required and
/// type-mismatch errors surface as <see cref="InvalidToolArgumentException"/>,
/// which the protocol layer converts to a structured -32602 response. The
/// messages are the exact text a caller sees, so they are part of the contract.
/// </summary>
internal sealed class ToolArguments : IToolArguments
{
    private readonly JsonObject? _args;
    private readonly string _toolName;

    public ToolArguments(JsonObject? args, string toolName)
    {
        _args = args;
        _toolName = toolName;
    }

    public string ToolName => _toolName;

    public T Required<T>(string name)
    {
        var node = _args?[name];
        if (node == null)
        {
            throw new InvalidToolArgumentException(
                $"Missing required parameter '{name}' for tool '{_toolName}'");
        }
        try
        {
            return node.GetValue<T>();
        }
        catch (Exception ex)
        {
            throw new InvalidToolArgumentException(
                $"Parameter '{name}' for tool '{_toolName}' has wrong type: {ex.Message}");
        }
    }

    public T? Optional<T>(string name) where T : class
    {
        var node = _args?[name];
        if (node == null)
            return null;
        try
        {
            return node.GetValue<T>();
        }
        catch (Exception ex)
        {
            throw new InvalidToolArgumentException(
                $"Parameter '{name}' for tool '{_toolName}' has wrong type: {ex.Message}");
        }
    }

    public T? OptionalStruct<T>(string name) where T : struct
    {
        var node = _args?[name];
        if (node == null)
            return null;
        try
        {
            return node.GetValue<T>();
        }
        catch (Exception ex)
        {
            throw new InvalidToolArgumentException(
                $"Parameter '{name}' for tool '{_toolName}' has wrong type: {ex.Message}");
        }
    }

    public string Optional(string name, string fallback)
    {
        return Optional<string>(name) ?? fallback;
    }
}
