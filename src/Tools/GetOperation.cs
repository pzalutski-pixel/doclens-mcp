using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>get — resolve a key (source id, source#heading, source#heading@position, or source:first-last) to its content.</summary>
internal sealed class GetOperation : ToolOperation
{
    private readonly ContentResolver _content;

    public GetOperation(SyncGate gate, CompletenessPolicy completeness, ContentResolver content)
        : base(gate, completeness)
    {
        _content = content;
    }

    public override ToolDefinition Definition { get; } = new("get", ReadOnly: true,
        new
        {
            name = "get",
            description = "Resolve a key to its content: a source id for the whole document, 'source#Heading / Path' for a section and its subsections or 'source#Heading / Path@2' for its second piece, as map and search name them, or 'source:120-140' for those lines of the file as written. tableHeader is the header row of the table a piece starts in.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    key = new { type = "string", description = "docs/file.md | docs/file.md#Heading / Sub | docs/file.md#Heading / Sub@2 | docs/file.md#@1 (front matter, or text before the first heading) | docs/file.md:120-140 (lines as written) | docs/file.md:120" },
                    maxChars = new { type = "integer", description = "Cap on returned text (default 20000)" }
                },
                required = new[] { "key" }
            }
        });

    protected override async Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget)
    {
        var key = args.Required<string>("key");
        var maxChars = args.OptionalStruct<int>("maxChars");
        var verified = await GateAsync(budget);

        if (string.IsNullOrWhiteSpace(key))
            return Invalid("key must not be empty");
        var cap = Math.Clamp(maxChars ?? ContentResolver.DefaultMaxChars, CitedText.Least, CitedText.Most);

        var resolved = await _content.ResolveAsync(key, cap, budget.Token);
        if (resolved.Error != null)
            return ToolResult.FromError(resolved.Error);
        // A resolution carries either an error or data; the error was returned above.
        return Answer(resolved.Data!, Completeness.ForExactRetrieval(verified, resolved.LeftOut, resolved.Source), resolved.NextTools);
    }
}
