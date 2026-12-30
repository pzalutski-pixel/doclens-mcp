using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// map — the overview an agent asks for first: what the corpus, or one folder or document of it, holds, at the deepest
/// level that fits the size <see cref="MapPage"/> holds an answer to, or at the level asked for, paged by a cursor when
/// that takes more than one answer.
/// </summary>
internal sealed class MapOperation : ToolOperation
{
    private readonly CorpusMap _map;
    private readonly ScopeResolver _scopes;

    public MapOperation(SyncGate gate, CompletenessPolicy completeness, CorpusMap map, ScopeResolver scopes)
        : base(gate, completeness)
    {
        _map = map;
        _scopes = scopes;
    }

    public override ToolDefinition Definition { get; } = new("map", ReadOnly: true,
        new
        {
            name = "map",
            description = "Overview of the corpus in about 4,000 tokens: every document with its headings if they fit, else every document, else its folders. Call first. Pass a folder or document it lists as path to see that part deeper; a document's own map adds its numbered items and front matter. direct: documents in the folder itself. modified: the day a file was saved.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Map only this folder or document: docs/design or docs/design/map.md" },
                    detail = new { type = "string", description = "headings, documents or folders, paged when long (default: the deepest that fits)" },
                    cursor = new { type = "string", description = "nextCursor from the previous page" }
                }
            }
        });

    protected override async Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget)
    {
        var path = args.Optional<string>("path");
        var detail = args.Optional("detail", "").Trim().ToLowerInvariant();
        var cursor = args.Optional<string>("cursor");
        var verified = await GateAsync(budget);

        if (detail is not ("" or CorpusMap.Headings or CorpusMap.Documents or CorpusMap.Folders))
        {
            return Invalid($"Unknown detail '{QuotedText.Of(detail)}'",
                "Use headings, documents or folders, or leave it out for the deepest that fits.");
        }
        var (offset, digest) = Cursor.Parse(cursor);
        if (offset < 0)
            return Invalid($"Invalid cursor '{QuotedText.Of(cursor ?? "")}'", Cursor.Hint);
        var (scope, unknown) = _scopes.Resolve(path);
        if (unknown != null)
            return ToolResult.FromError(unknown);

        // The page is sized to the answer it is written in, so the reasons the answer carries are asked for first.
        var reasons = Completeness.Build(exactOperation: true, verified, wholeCorpus: scope.IsCorpus).Reasons;
        if (_map.Build(scope, detail.Length == 0 ? null : detail, offset, digest, reasons) is not { } page)
        {
            return Invalid($"The page cursor '{QuotedText.Of(cursor!)}' is of another map: the corpus changed since, or path or detail did",
                "Pass the path and detail of the page it came from, or start again without a cursor.");
        }
        var meta = Completeness.Build(exactOperation: true, verified, page.Total, page.Returned, page.NextCursor,
            wholeCorpus: scope.IsCorpus);
        return Answer(page.Response, meta, "search", "get");
    }
}
