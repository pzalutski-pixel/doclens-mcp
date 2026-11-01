using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// map — the corpus outline an agent loads first, a page at a time within the size <see cref="MapPage"/> holds an answer
/// to, paged by a cursor.
/// </summary>
internal sealed class MapOperation : ToolOperation
{
    private readonly CorpusMap _map;

    public MapOperation(SyncGate gate, CompletenessPolicy completeness, CorpusMap map)
        : base(gate, completeness)
    {
        _map = map;
    }

    public override ToolDefinition Definition { get; } = new("map", ReadOnly: true,
        new
        {
            name = "map",
            description = "Outline of the corpus: every document with its title, status and headings (each with its line range, piece count and the labels of its pieces that are numbered list items), and exact totals. Call first. A page stays within about 4,000 tokens; a note says where it stopped and nextCursor goes on. detail=concise fits more documents to a page.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    detail = new { type = "string", description = "full (default) or concise (titles, status and warning counts only; no metadata or headings)" },
                    limit = new { type = "integer", description = "Most documents on a page (default 500); totals are always reported" },
                    cursor = new { type = "string", description = "nextCursor from the previous page" }
                }
            }
        });

    protected override async Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget)
    {
        var detail = args.Optional("detail", "full");
        var limit = args.OptionalStruct<int>("limit");
        var cursor = args.Optional<string>("cursor");
        var verified = await GateAsync(budget);

        var concise = detail.Trim().Equals("concise", StringComparison.OrdinalIgnoreCase);
        if (!concise && !detail.Trim().Equals("full", StringComparison.OrdinalIgnoreCase))
            return Invalid($"Unknown detail '{QuotedText.Of(detail)}'", "Use full or concise.");
        var (offset, digest) = Cursor.Parse(cursor);
        if (offset < 0)
            return Invalid($"Invalid cursor '{QuotedText.Of(cursor ?? "")}'", Cursor.Hint);

        var cap = Math.Clamp(limit ?? CorpusMap.DefaultLimit, 1, 5000);
        // The page is sized to the answer it is written in, so the reasons the answer carries are asked for first.
        var reasons = Completeness.ForCorpus(verified).Reasons;
        // A next page is refused only when the outline it would be cut from has changed since the cursor was issued.
        if (_map.Build(concise, cap, offset, digest, reasons) is not { } page)
            return Invalid(Cursor.Stale(cursor!), Cursor.StaleHint);
        var meta = Completeness.Build(exactOperation: true, verified, page.Response.DocumentsTotal, page.Response.Documents.Count,
            page.NextCursor);
        return Answer(page.Response, meta, "search", "get");
    }
}
