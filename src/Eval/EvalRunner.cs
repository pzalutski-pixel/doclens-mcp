using System.Diagnostics;
using System.Text.Json.Nodes;
using DocLensMcp.Application.Queries;
using DocLensMcp.Contracts;
using DocLensMcp.Tools;

namespace DocLensMcp.Eval;

/// <summary>
/// One search an eval asked: the question it asks, as itself or as one of its variants, the keys the
/// search answered with in the order an agent reads them, its passages and then its pointers, how many
/// of them are passages, the keys relevant to it, how long the call took, and the first reason its answer
/// gave for a ranking cut short, or null.
/// </summary>
internal sealed record QueryRun(string QuestionId, string Kind, IReadOnlyList<string> Ranked, int Passages,
    IReadOnlySet<string> Relevant, TimeSpan Latency, string? CutShort = null);

/// <summary>
/// What one configuration did over a fixture: how its pieces were cut and embedded, the page size its searches
/// answered at, how long the first index of the corpus took, and how long until every piece had its vector too, the
/// process's peak working set once it was done, and every search it asked.
/// </summary>
internal sealed record ConfigurationRun(string Name, PieceSetup Setup, int PageSize, TimeSpan FirstIndex, TimeSpan FirstIndexWithVectors,
    long PeakWorkingSet, IReadOnlyList<QueryRun> Queries);

/// <summary>What one configuration came to: its run, or why it could not be measured as it is meant.</summary>
internal sealed record ConfigurationOutcome(string Name, ConfigurationRun? Run, string? Skipped);

/// <summary>
/// Runs what the server runs: for each configuration, the server's own composition with a fresh index in a
/// directory of its own, or with the index and vectors a kept folder holds, the corpus opened through load_corpus
/// and every gold question and variant asked through search at its default page size, as an agent calls them. A configuration whose vector list or
/// reranker needs a model that is off, not on disk or does not load is skipped, saying why; its reranker is
/// loaded before the first search, so no search's time box is spent loading it.
/// </summary>
internal sealed class EvalRunner
{
    private readonly Func<string, string?> _settings;
    private readonly string _workRoot;
    private readonly TimeProvider _time;
    private readonly Func<DocLensConfig, ComposedTools> _compose;

    /// <summary>
    /// <paramref name="settings"/> are the DOCLENS_* settings every run is read from, as the environment sets them;
    /// a run given no folder to keep has its index in a new directory under <paramref name="workRoot"/>, deleted when it ends;
    /// <paramref name="compose"/> builds the server's tools for a configuration.
    /// </summary>
    public EvalRunner(Func<string, string?> settings, string workRoot, TimeProvider time, Func<DocLensConfig, ComposedTools> compose)
    {
        _settings = settings;
        _workRoot = workRoot;
        _time = time;
        _compose = compose;
    }

    /// <summary>
    /// Scores <paramref name="configuration"/> over <paramref name="gold"/>. With <paramref name="kept"/>, the run's data
    /// directory is that folder, which stays: a run finds the index and the vectors an earlier one left there, and embeds
    /// only the texts that have no vector yet.
    /// </summary>
    public async Task<ConfigurationOutcome> RunAsync(EvalConfiguration configuration, string corpusPath, GoldSet gold, string? kept,
        CancellationToken cancellationToken)
    {
        var dataDir = kept ?? Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
        // An eval is no client's server, so it asks no server that shares a kept folder to stop.
        var config = configuration.Read(_settings) with { CorpusPath = null, DataDir = dataDir, OneServerPerClient = false };
        try
        {
            var composed = _compose(config);
            using (composed.Tools)
            {
                if (await UnavailableAsync(config, composed.Models, cancellationToken) is { } missing)
                    return new ConfigurationOutcome(configuration.Name, null, missing);
                return await RunAsync(configuration.Name, config, composed, corpusPath, gold, cancellationToken);
            }
        }
        finally
        {
            if (kept == null)
                TryDelete(dataDir);
        }
    }

    private async Task<ConfigurationOutcome> RunAsync(string name, DocLensConfig config, ComposedTools composed, string corpusPath,
        GoldSet gold, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        var load = await CallAsync(composed.Tools, config, "load_corpus", new JsonObject { ["corpusPath"] = corpusPath },
            cancellationToken);
        var firstIndex = _time.GetElapsedTime(started);
        if (!load.Success)
            throw new EvalStoppedException($"the corpus {corpusPath} did not load: {load.Error!.Code}: {load.Error.Message}");
        // A load that succeeded leaves its corpus open.
        var plan = composed.Corpus.Current!.Plan;
        if (config.Search.Vector > 0 && composed.Corpus.Current.Vectors is { Embeds: false } none)
            return new ConfigurationOutcome(name, null,
                $"its vector list needs the embedding model: {none.Unavailable ?? "no vector is made"}");
        // The searches start once the background embedding has settled, so every run asks the same index.
        await composed.Embeddings.SettledAsync(cancellationToken);
        var withVectors = _time.GetElapsedTime(started);

        var relevant = GoldUnits.Of(gold, composed.Units.InDocument);
        var queries = new List<QueryRun>();
        foreach (var question in gold.Questions)
        {
            var asked = new[] { (Kind: QueryKinds.Question, question.Text) }.Concat(question.Variants.Select(v => (v.Kind, v.Text)));
            foreach (var (kind, text) in asked)
            {
                var searchStarted = _time.GetTimestamp();
                var result = await CallAsync(composed.Tools, config, "search", new JsonObject { ["query"] = text }, cancellationToken);
                var latency = _time.GetElapsedTime(searchStarted);
                if (!result.Success)
                    throw new EvalStoppedException(
                        $"question '{question.Id}': search for \"{text}\" failed: {result.Error!.Code}: {result.Error.Message}");
                // A successful search always answers with its response and its contract.
                var page = (SearchResponse)result.Data!;
                var ranked = page.Passages.Select(p => p.Key).Concat(page.Pointers.Select(p => p.Key)).ToList();
                queries.Add(new QueryRun(question.Id, kind, ranked, page.Passages.Count, relevant[question.Id], latency,
                    result.Meta!.Reasons.FirstOrDefault(CutsRankingShort)));
            }
        }
        return new ConfigurationOutcome(name, new ConfigurationRun(name, new PieceSetup(plan.Sizing.Cut, plan.Embedder?.Name),
            SearchOperation.PageSize(null, config.MaxResults), firstIndex, withVectors, PeakWorkingSet(), queries), null);
    }

    /// <summary>
    /// Why <paramref name="config"/> cannot be measured as it is meant, or null: its vector list needs the embedding model,
    /// or it reranks, and that model is off, not on disk whole, or did not load. The reranker is loaded here by scoring
    /// one pair, outside any search.
    /// </summary>
    private static async Task<string?> UnavailableAsync(DocLensConfig config, SearchModels models, CancellationToken cancellationToken)
    {
        if (config.Search.Vector > 0 && NotReady(models.Embedding()) is { } embedding)
            return $"its vector list needs the embedding model: {embedding}";
        if (config.Rerank != RerankMode.Local)
            return null;
        if (NotReady(models.Reranker()) is { } reranker)
            return $"it reranks, and needs the reranker: {reranker}";
        try
        {
            await models.LoadRerankerAsync(cancellationToken);
            return null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return $"it reranks, and the reranker did not run: {ex.GetType().Name}: {LogText.Clip(ex.Message)}";
        }
    }

    /// <summary>Whether an answer's reason says its ranking was cut short: no vector list for the question, or no rerank.</summary>
    private static bool CutsRankingShort(string reason) =>
        reason.StartsWith(VectorList.ProblemPrefix, StringComparison.Ordinal)
        || reason.StartsWith(SearchRerank.ProblemPrefix, StringComparison.Ordinal);

    /// <summary>Why a model is not there to run, from its report, or null when it is.</summary>
    private static string? NotReady(ModelReport report) =>
        report.State is ModelStates.Off or ModelStates.Missing or ModelStates.Partial or ModelStates.Downloading or ModelStates.Failed
            ? report.Problem ?? $"{report.Model} is {report.State}"
            : null;

    /// <summary>
    /// One call, bounded as the dispatcher bounds it: a call's time, or a load's for the tool that opens a
    /// corpus, on the one clock. A call that throws what the dispatcher would answer with an error stops the eval.
    /// </summary>
    private async Task<ToolResult> CallAsync(ToolSet tools, DocLensConfig config, string name, JsonObject arguments,
        CancellationToken cancellationToken)
    {
        var operation = tools.Operations.First(o => o.Definition.Name == name);
        var load = TimeSpan.FromSeconds(config.LoadTimeoutSeconds);
        using var budget = new CallBudget(operation.Definition.OpensACorpus ? load : TimeSpan.FromSeconds(config.TimeoutSeconds), load,
            _time, cancellationToken);
        try
        {
            return await operation.ExecuteAsync(new ToolArguments(arguments, name), budget);
        }
        catch (OperationCanceledException ex) when (budget.RanOut && !cancellationToken.IsCancellationRequested)
        {
            throw new EvalStoppedException($"{name} ran out of its {budget.Limit.TotalSeconds:0}-second limit", ex);
        }
        catch (Exception ex) when (ex is VerificationFailedException or InvalidToolArgumentException or CorpusNotLoadedException)
        {
            throw new EvalStoppedException($"{name} failed: {ex.Message}", ex);
        }
    }

    /// <summary>The most memory the process has held in RAM since it started.</summary>
    private static long PeakWorkingSet()
    {
        using var self = Process.GetCurrentProcess();
        self.Refresh();
        return self.PeakWorkingSet64;
    }

    /// <summary>A run's index goes with the run; a directory still held is left in the temporary folder.</summary>
    private static void TryDelete(string dataDir)
    {
        try
        {
            if (Directory.Exists(dataDir))
                Directory.Delete(dataDir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing reads it again: every run makes a directory of its own.
        }
    }
}
