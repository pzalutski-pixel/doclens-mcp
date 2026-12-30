using System.Text;
using System.Text.Json.Nodes;
using DocLensMcp.Application.Queries;
using static System.FormattableString;

namespace DocLensMcp.Eval;

/// <summary>The quality metrics a report and a baseline name, in the order both list them.</summary>
internal static class QualityMetrics
{
    /// <summary>Recall over a search's passages, the pieces an agent reads whole: the headline.</summary>
    public static readonly string RecallAtPassages = Invariant($"recall@{SearchPage.Passages}");

    /// <summary>Recall over the pieces of a default page, its passages and its pointers.</summary>
    public static readonly string RecallAtPage = Invariant($"recall@{SearchPage.Entries}");

    public const string Mrr = "mrr";
    public const string NdcgAt10 = "ndcg@10";

    public static readonly IReadOnlyList<string> Names = new[] { RecallAtPassages, RecallAtPage, Mrr, NdcgAt10 };

    /// <summary>The cutoff of nDCG@10.</summary>
    public const int Cutoff = 10;
}

/// <summary>
/// The scores of one kind of search, each the mean over its searches of the list an agent reads, a search's passages
/// and then its pointers: recall over the passages, which are the first 8 pieces unless the answer's size moved some to
/// pointers; recall over the first 20 pieces, passages and pointers; reciprocal rank of the first hit; and nDCG at 10;
/// with the median and 95th percentile of how long the searches took.
/// </summary>
internal sealed record KindScore(int Searches, double RecallAtPassages, double RecallAtPage, double Mrr, double NdcgAt10,
    double LatencyP50Ms, double LatencyP95Ms)
{
    /// <summary>The quality metrics by name, in <see cref="QualityMetrics.Names"/> order.</summary>
    public IReadOnlyList<(string Name, double Value)> Quality => new[]
    {
        (QualityMetrics.RecallAtPassages, RecallAtPassages), (QualityMetrics.RecallAtPage, RecallAtPage), (QualityMetrics.Mrr, Mrr),
        (QualityMetrics.NdcgAt10, NdcgAt10)
    };

    public static KindScore Of(IReadOnlyList<QueryRun> queries)
    {
        var latencies = queries.Select(q => q.Latency.TotalMilliseconds).ToList();
        return new KindScore(queries.Count,
            queries.Average(q => RankingMetrics.Recall(q.Ranked, q.Relevant, q.Passages)),
            queries.Average(q => RankingMetrics.Recall(q.Ranked, q.Relevant, SearchPage.Entries)),
            queries.Average(q => RankingMetrics.ReciprocalRank(q.Ranked, q.Relevant)),
            queries.Average(q => RankingMetrics.Ndcg(q.Ranked, q.Relevant, QualityMetrics.Cutoff)),
            RankingMetrics.Percentile(latencies, 0.5)!.Value,
            RankingMetrics.Percentile(latencies, 0.95)!.Value);
    }
}

/// <summary>
/// One configuration's scores: how its pieces were cut and embedded, its scores per kind of search that was asked and
/// over all of them, the searches whose page held no relevant piece, how many searches' answers said their ranking was
/// cut short and the first such reason, and what its run measured of the machine: the first index, the first index with
/// every piece's vector, and the peak working set.
/// </summary>
internal sealed record ConfigurationScore(string Name, PieceSetup Setup, int PageSize, double FirstIndexMs, double FirstIndexWithVectorsMs,
    long PeakWorkingSetBytes, IReadOnlyDictionary<string, KindScore> Kinds, IReadOnlyList<string> NoHit, int CutShort = 0,
    string? FirstCutShort = null)
{
    public static ConfigurationScore Of(ConfigurationRun run)
    {
        var kinds = new Dictionary<string, KindScore>(StringComparer.Ordinal);
        foreach (var kind in QueryKinds.Rows)
        {
            var queries = kind == QueryKinds.Overall ? run.Queries : run.Queries.Where(q => q.Kind == kind).ToList();
            if (queries.Count > 0)
                kinds[kind] = KindScore.Of(queries);
        }
        var noHit = run.Queries.Where(q => !q.Ranked.Any(q.Relevant.Contains)).Select(q => $"{q.QuestionId} {q.Kind}").ToList();
        var cutShort = run.Queries.Where(q => q.CutShort != null).ToList();
        return new ConfigurationScore(run.Name, run.Setup, run.PageSize, run.FirstIndex.TotalMilliseconds,
            run.FirstIndexWithVectors.TotalMilliseconds, run.PeakWorkingSet, kinds, noHit, cutShort.Count,
            cutShort.FirstOrDefault()?.CutShort);
    }

    /// <summary>The rows this configuration has, in report order.</summary>
    public IEnumerable<(string Kind, KindScore Score)> Rows => QueryKinds.Rows.Where(Kinds.ContainsKey).Select(k => (k, Kinds[k]));
}

/// <summary>A configuration the eval did not measure, and why: a model it needs is off, not on disk or did not load.</summary>
internal sealed record SkippedConfiguration(string Name, string Why);

/// <summary>
/// What an eval found over one fixture: one table per configuration it measured and one line per configuration it
/// skipped, as text or as one JSON object. <paramref name="Data"/> is the folder the runs kept their indexes and vectors
/// in, or null when each run started with none.
/// </summary>
internal sealed record EvalReport(string Fixture, string Corpus, int Questions, IReadOnlyList<ConfigurationScore> Configurations,
    IReadOnlyList<SkippedConfiguration> Skipped, string? Data = null)
{
    public string ToText()
    {
        var text = new StringBuilder();
        var searches = Configurations.Count == 0 ? 0 : Configurations[0].Kinds[QueryKinds.Overall].Searches;
        text.Append(Invariant($"doclens eval {Fixture}: {Questions} questions, {searches} searches per configuration\n"));
        text.Append("corpus ").Append(Corpus).Append('\n');
        if (Data != null)
            text.Append("data ").Append(Data).Append(", so the index and vector times are of what it did not hold yet\n");
        PieceSetup? setup = null;
        foreach (var configuration in Configurations)
        {
            text.Append('\n');
            // Said once for the configurations that share it, which all do unless one names a model of its own.
            if (configuration.Setup != setup)
                text.Append("pieces cut by ").Append(setup = configuration.Setup).Append('\n');
            text.Append(Invariant($"{configuration.Name}: page size {configuration.PageSize}, "));
            text.Append(Invariant($"first index {configuration.FirstIndexMs:F1} ms, "));
            text.Append(Invariant($"with vectors {configuration.FirstIndexWithVectorsMs:F1} ms, "));
            text.Append(Invariant($"peak working set {configuration.PeakWorkingSetBytes / 1048576.0:F1} MiB\n"));
            text.Append(Invariant($"{"kind",-12}{"searches",9}{QualityMetrics.RecallAtPassages,11}{QualityMetrics.RecallAtPage,11}"));
            text.Append(Invariant($"{"mrr",9}{"ndcg@10",9}{"p50 ms",9}{"p95 ms",9}\n"));
            foreach (var (kind, score) in configuration.Rows)
            {
                text.Append(Invariant($"{kind,-12}{score.Searches,9}{score.RecallAtPassages,11:F4}{score.RecallAtPage,11:F4}{score.Mrr,9:F4}"));
                text.Append(Invariant($"{score.NdcgAt10,9:F4}{score.LatencyP50Ms,9:F1}{score.LatencyP95Ms,9:F1}\n"));
            }
            text.Append(configuration.NoHit.Count == 0 ? "no hit: none\n" : $"no hit: {string.Join(", ", configuration.NoHit)}\n");
            if (configuration.FirstCutShort is { } first)
                text.Append(Invariant($"ranking cut short: {configuration.CutShort} searches, first: {first}\n"));
        }
        foreach (var skipped in Skipped)
            text.Append('\n').Append(skipped.Name).Append(": skipped, ").Append(skipped.Why).Append('\n');
        return text.ToString();
    }

    public JsonObject ToJson()
    {
        var configurations = new JsonArray();
        foreach (var configuration in Configurations)
        {
            var kinds = new JsonObject();
            foreach (var (kind, score) in configuration.Rows)
            {
                var row = new JsonObject { ["searches"] = score.Searches };
                foreach (var (name, value) in score.Quality)
                    row[name] = Math.Round(value, 4);
                row["latencyP50Ms"] = Math.Round(score.LatencyP50Ms, 1);
                row["latencyP95Ms"] = Math.Round(score.LatencyP95Ms, 1);
                kinds[kind] = row;
            }
            configurations.Add(new JsonObject
            {
                ["name"] = configuration.Name,
                ["cut"] = configuration.Setup.Cut,
                ["model"] = configuration.Setup.Model,
                ["pageSize"] = configuration.PageSize,
                ["firstIndexMs"] = Math.Round(configuration.FirstIndexMs, 1),
                ["firstIndexWithVectorsMs"] = Math.Round(configuration.FirstIndexWithVectorsMs, 1),
                ["peakWorkingSetBytes"] = configuration.PeakWorkingSetBytes,
                ["kinds"] = kinds,
                ["noHit"] = new JsonArray(configuration.NoHit.Select(n => (JsonNode)JsonValue.Create(n)).ToArray()),
                ["cutShort"] = configuration.CutShort,
                ["firstCutShort"] = configuration.FirstCutShort
            });
        }
        return new JsonObject
        {
            ["fixture"] = Fixture,
            ["corpus"] = Corpus,
            ["data"] = Data,
            ["questions"] = Questions,
            ["configurations"] = configurations,
            ["skipped"] = new JsonArray(Skipped.Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["why"] = s.Why }).ToArray())
        };
    }
}
