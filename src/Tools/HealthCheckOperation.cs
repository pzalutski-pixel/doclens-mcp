using DocLensMcp.Application;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>health_check — server and corpus status. Does not synchronize, and says so.</summary>
internal sealed class HealthCheckOperation : ToolOperation
{
    private readonly HealthReport _health;

    public HealthCheckOperation(SyncGate gate, CompletenessPolicy completeness, HealthReport health)
        : base(gate, completeness)
    {
        _health = health;
    }

    public override ToolDefinition Definition { get; } = new("health_check", ReadOnly: true,
        new
        {
            name = "health_check",
            description = "Server and corpus status: counts, sync mode and last verification, the formats this build reads, the schema version, and the embedding model and reranker with the state of each file. Does not synchronize.",
            inputSchema = new { type = "object", properties = new { } }
        })
    {
        Synchronizes = false
    };

    protected override Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget)
    {
        var data = _health.Build();
        // Whether a corpus is open is read from the section the report built; asking the holder again
        // could disagree with it if a load or close ran in between.
        var loaded = data.Corpus is LoadedCorpusSection;
        var meta = loaded ? Completeness.ForHealthCheck() : Completeness.NoCorpusLoaded();
        return Task.FromResult(Answer(data, meta, loaded ? new[] { "map" } : new[] { "load_corpus" }));
    }
}
