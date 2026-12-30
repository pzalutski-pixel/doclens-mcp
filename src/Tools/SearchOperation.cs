using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// search — ranked retrieval over the pieces of the corpus, or of one folder or document of it, by keyword, by fuzzy
/// keyword and by vector, merged and optionally reranked, answered with the best of them whole and pointers to the
/// next, within the size <see cref="SearchPage"/> holds an answer to. Always best_effort.
/// </summary>
internal sealed class SearchOperation : ToolOperation
{
    private readonly SearchService _search;
    private readonly ScopeResolver _scopes;
    private readonly int _maxResults;

    public SearchOperation(SyncGate gate, CompletenessPolicy completeness, SearchService search,
        ScopeResolver scopes, int maxResults)
        : base(gate, completeness)
    {
        _search = search;
        _scopes = scopes;
        _maxResults = maxResults;
    }

    public override ToolDefinition Definition { get; } = new("search", ReadOnly: true,
        new
        {
            name = "search",
            description = "Search the corpus by words, spelling (misspellings corrected) and meaning: up to 8 passages, each a whole piece, then one-line pointers to more, which get reads by key. found: which of the three ranked the passage. status and date are the document's own; modified is the day its file was saved. tableHeader heads the table a passage starts in. Notes say what was left out or not found.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string", description = "Free text" },
                    path = new { type = "string", description = "Search only this folder or document: docs/design or docs/design/map.md" },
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
        var path = args.Optional<string>("path");
        var limit = args.OptionalStruct<int>("limit");
        var cursor = args.Optional<string>("cursor");
        var verified = await GateAsync(budget);

        var words = FtsQueryBuilder.Words(query);
        if (words.Count == 0)
            return Invalid("query must contain at least one word");
        var pageSize = PageSize(limit, _maxResults);
        if (!SearchCursor.TryParse(cursor, out var from))
            return Invalid($"Invalid cursor '{QuotedText.Of(cursor ?? "")}'", Cursor.Hint);
        var (scope, unknown) = _scopes.Resolve(path);
        if (unknown != null)
            return ToolResult.FromError(unknown);
        if (from?.IsOf(query, scope) == false)
        {
            return Invalid($"The page cursor '{QuotedText.Of(cursor!)}' was issued for another query or path",
                "Pass the query and the path of the page it came from.");
        }

        // The page is sized to the answer it is written in, so it asks for the reasons an answer from its documents carries.
        IReadOnlyList<string> Reasons(IReadOnlyCollection<string>? documents) =>
            Completeness.Build(exactOperation: false, verified, wholeCorpus: documents == null, documents: documents).Reasons;
        // A next page is refused only when the corpus's text, and with it the ranking, changed since the cursor was issued.
        if (await _search.RunAsync(query, words, scope, pageSize, from, Reasons, budget.Token) is not { } outcome)
            return Invalid(Cursor.Stale(cursor!), Cursor.StaleHint);
        var meta = Completeness.Build(exactOperation: false, verified, outcome.Total, outcome.Returned, outcome.NextCursor,
            outcome.Problems, wholeCorpus: outcome.Documents == null, documents: outcome.Documents);
        return Answer(outcome.Response, meta, "get", "map");
    }
}
