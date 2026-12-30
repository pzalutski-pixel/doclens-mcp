using System.Text.Json;
using System.Text.Json.Nodes;
using DocLensMcp.Contracts;
using DocLensMcp.Tools;

namespace DocLensMcp.Protocol;

/// <summary>
/// The tool surface on the wire: the operations in publication order, their
/// schemas, and dispatch by name. List order is tools/list order
/// (deterministic, as the 2026-07-28 revision asks). Descriptions are terse and
/// written for an agent deciding which tool to call; the tools/list size test
/// caps the whole surface at 16 KB.
/// </summary>
internal sealed class ToolRegistry
{
    private readonly Dictionary<string, IToolOperation> _byName;

    public ToolRegistry(IReadOnlyList<IToolOperation> operations)
    {
        Operations = operations;
        Definitions = operations.Select(o => o.Definition).ToList();
        _byName = operations.ToDictionary(o => o.Definition.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<IToolOperation> Operations { get; }

    public IReadOnlyList<ToolDefinition> Definitions { get; }

    /// <summary>The names of the arguments the named tool takes, as its schema declares them; null for a tool there is none of.</summary>
    public IReadOnlyList<string>? ArgumentsOf(string name) => !_byName.TryGetValue(name, out var operation) ? null
        : JsonSerializer.SerializeToNode(operation.Definition.Schema, Json.WireOptions)?["inputSchema"]?["properties"] is JsonObject properties
            ? properties.Select(p => p.Key).ToList()
            : Array.Empty<string>();

    /// <summary>The <c>tools/list</c> result body, identical in both protocol eras.</summary>
    public JsonObject ToolsListResult() => new()
    {
        ["tools"] = JsonSerializer.SerializeToNode(BuildToolSchemas(), Json.WireOptions)
    };

    public List<object> BuildToolSchemas() => Definitions
        .Select(d =>
        {
            // A ToolDefinition.Schema is an object literal the operation owns, so it always serializes to a JSON object.
            var node = JsonSerializer.SerializeToNode(d.Schema, Json.WireOptions)!.AsObject();
            node["annotations"] = d.ReadOnly
                ? new JsonObject { ["readOnlyHint"] = true }
                : new JsonObject { ["readOnlyHint"] = false, ["destructiveHint"] = false };
            return (object)node;
        })
        .ToList();

    /// <summary>Whether the named tool opens a corpus, and so runs under the load's bound rather than a call's.</summary>
    public bool OpensACorpus(string name) => _byName.TryGetValue(name, out var operation) && operation.Definition.OpensACorpus;

    /// <summary>
    /// Whether the named tool synchronizes the corpus that is open, rather than opening one itself or only reporting its
    /// status: such a call first opens the corpus again for an embedding model that has arrived since it was opened.
    /// </summary>
    public bool SynchronizesTheOpenCorpus(string name) =>
        _byName.TryGetValue(name, out var operation) && operation.Definition.Synchronizes && !operation.Definition.OpensACorpus;

    public Task<ToolResult> DispatchAsync(string name, IToolArguments args, CallBudget budget)
    {
        if (!_byName.TryGetValue(name, out var operation))
        {
            throw new InvalidToolArgumentException($"Unknown tool: {QuotedText.Of(name)}");
        }
        return operation.ExecuteAsync(args, budget);
    }
}
