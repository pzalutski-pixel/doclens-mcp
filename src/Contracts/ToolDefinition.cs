namespace DocLensMcp.Contracts;

/// <summary>
/// One record per MCP tool: the dispatch name, whether the tool mutates index
/// state, and the published schema object. Each operation owns its definition,
/// so a tool cannot be published without an implementation, dispatched without
/// a schema, or drift between separate lists. ReadOnly drives the published MCP
/// annotations (readOnlyHint / destructiveHint) and is deliberately required —
/// a new tool must declare whether it mutates rather than inherit a default.
/// </summary>
internal sealed record ToolDefinition(string Name, bool ReadOnly, object Schema)
{
    /// <summary>
    /// True for the tool that opens a corpus: its first load reads every document, so it runs under
    /// DOCLENS_LOAD_TIMEOUT_SECONDS rather than a call's DOCLENS_TIMEOUT_SECONDS. Not published.
    /// </summary>
    public bool OpensACorpus { get; init; }

    /// <summary>
    /// False for a tool that reports status without synchronizing the corpus, which therefore never opens it again for an
    /// embedding model that arrived after it was opened. Not published.
    /// </summary>
    public bool Synchronizes { get; init; } = true;
}
