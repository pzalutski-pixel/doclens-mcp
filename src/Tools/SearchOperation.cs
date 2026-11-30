using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// search — ranked retrieval over the corpus's pieces by keyword, by fuzzy keyword and by vector, merged and optionally
/// reranked, answered with the best of them whole and pointers to the next, within the size <see cref="SearchPage"/>
/// holds an answer to. Always best_effort.
/// </summary>
internal sealed class SearchOperation : ToolOperation
{
    private readonly SearchService _search;
    private readonly int _maxResults;

    public SearchOperation(SyncGate gate, CompletenessPolicy completeness, SearchService search,
        int maxResults)
        : base(gate, completeness)
    {
        _search = search;
        _maxResults = maxResults;
    }

    public override ToolDefinition Definition { get; } = new("search", ReadOnly: true,
        new
        {
            name = "search",
            description = "Ranked keyword, fuzzy and vector search of the corpus: up to 8 passages, each piece whole and verbatim with key, source, heading, label, lines, file date and score, then one-line pointers (key, heading, label, lines, first sentence). All within about 4,000 tokens; notes say when passages became pointers, the page ended early or nothing matched. Always best_effort. get reads a pointer by its key.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string", description = "Free text" },
                    limit = new { type = "integer", description = "Pieces in the page, passages first (default 20: 8 passages, then pointers; at most DOCLENS_MAX_RESULTS and 200)" },
                    cursor = new { type = "string", description = "nextCursor from the previous page" }
                },
                required = new[] { "query" }
            }
        });

    /// <summary>
    /// How many pieces a page of a search holds, passages first: the limit asked for, or the default page, and at most
    /// the configured number of results and 200.
    /// </summary>
    public static int PageSize(int? limit, int configured) =>
        Math.Clamp(limit ?? SearchPage.Entries, 1, Math.Clamp(configured, 1, 200));

    protected override async Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget)
    {
        var query = args.Required<string>("query");
        var limit = args.OptionalStruct<int>("limit");
        var cursor = args.Optional<string>("cursor");
        var verified = await GateAsync(budget);

        var words = FtsQueryBuilder.Words(query);
        if (words.Count == 0)
            return Invalid("query must contain at least one word");
        var pageSize = PageSize(limit, _maxResults);
        if (!SearchCursor.TryParse(cursor, out var from))
            return Invalid($"Invalid cursor '{QuotedText.Of(cursor ?? "")}'", Cursor.Hint);

        // The page is sized to the answer it is written in, so the reasons the answer carries are asked for first.
        var reasons = Completeness.Build(exactOperation: false, verified).Reasons;
        // A next page is refused only when the corpus's text, and with it the ranking, changed since the cursor was issued.
        if (await _search.RunAsync(query, words, pageSize, from, reasons, budget.Token) is not { } outcome)
            return Invalid(Cursor.Stale(cursor!), Cursor.StaleHint);
        var meta = Completeness.Build(exactOperation: false, verified, outcome.Total, outcome.Returned, outcome.NextCursor,
            outcome.Problems);
        return Answer(outcome.Response, meta, "get", "map");
    }
}
