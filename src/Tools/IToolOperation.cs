using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// One MCP tool: its published definition and the code that serves it. The
/// registry is a list of these; nothing else knows a tool's internals.
/// </summary>
internal interface IToolOperation
{
    ToolDefinition Definition { get; }

    /// <summary>Serves one call under its budget: the token it runs under, and the widening its sync may ask for.</summary>
    Task<ToolResult> ExecuteAsync(IToolArguments args, CallBudget budget);
}
