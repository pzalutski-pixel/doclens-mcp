using DocLensMcp.Application;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// What every operation shares: the sync gate, whose corpus turn the whole call holds, the completeness
/// policy, and the shortcut for an argument error. Anything else an operation needs is named in its own
/// constructor, and it keeps no state of its own.
/// </summary>
internal abstract class ToolOperation : IToolOperation
{
    private readonly SyncGate _gate;

    protected ToolOperation(SyncGate gate, CompletenessPolicy completeness)
    {
        _gate = gate;
        Completeness = completeness;
    }

    protected CompletenessPolicy Completeness { get; }

    public abstract ToolDefinition Definition { get; }

    /// <summary>
    /// Serves one call while holding the corpus turn, from its first read to its answer, so the call never
    /// interleaves with another or with a load; waiting for the turn ends with the call.
    /// </summary>
    public async Task<ToolResult> ExecuteAsync(IToolArguments args, CallBudget budget)
    {
        using (await _gate.TakeTurnAsync(budget.Token))
            return await RunAsync(args, budget);
    }

    /// <summary>The operation itself, run with the turn held.</summary>
    protected abstract Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget);

    /// <summary>The sync gate every corpus tool passes through, under the call's budget; true when this query verified the corpus.</summary>
    protected Task<bool> GateAsync(CallBudget budget) => _gate.VerifyAsync(budget);

    /// <summary>Builds every answer an operation gives: its data, its contract and the tools to call next.</summary>
    protected static ToolResult Answer(object data, ResponseMetadata meta, params string[] suggestedNextTools) =>
        ToolResult.Ok(data, meta, suggestedNextTools);

    protected static ToolResult Invalid(string message, string? hint = null) =>
        ToolResult.Fail(ErrorCodes.InvalidParameter, message, hint);
}
