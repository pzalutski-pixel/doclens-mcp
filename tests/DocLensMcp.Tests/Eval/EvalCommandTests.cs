using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// doclens eval over the tiny fixture: four questions, six variants, three documents. The scores below are
// worked out from what each configuration finds. Keyword search finds every question's passages first, the
// Sundays and the Tuesday ones both, since "Sundays" and "Tuesdays" stem as "Sundays" and "Tuesday" do, and
// every reworded one too. Of the misspellings, "tomatos" stems as "tomatoes" does; "tres" is held by no piece,
// so it matches as a prefix, and its stem "tre" begins "tree", which finds the pruning passage first; "spair kee"
// finds only "keeps", in the pests passage. So keyword scores 1 on every question and rewording, misspellings 2/3,
// and overall 9/10 on every metric. The fuzzy list corrects "kee" to "keep" and "key" (one edit each, one piece
// each, so in ordinal order), and the notes, the longer row, rank second to the pests passage in it; merged, the
// pests passage leads both lists and the key passage is second. The misspellings then score recall 1, MRR
// (1 + 1 + 1/2)/3 = 0.8333 and nDCG (2 + 1/log2 3)/3 = 0.8770; overall MRR 9.5/10 and nDCG 9.6309/10. No model file is
// on disk, so the configurations that need one are skipped.
public sealed class EvalCommandTests : IDisposable
{
    private readonly TestCorpus _fixture = TestCorpus.CopyEvalFixture("tiny");

    public void Dispose() => _fixture.Dispose();

    /// <summary>Why a configuration that needs the default embedding model is skipped here.</summary>
    internal const string NoEmbeddingModel =
        $"its vector list needs the embedding model: bge-small-en-v1.5-f16.gguf is not downloaded yet; {ModelStore.Fetch} downloads it";

    /// <summary>How pieces are cut when no model is there to count tokens.</summary>
    private const string PlainCut = "approximate tokens of four characters, at most 400 a piece";

    private async Task<(int Exit, string Output, string Error)> Eval(params string[] args) => await Eval(_ => null, args);

    /// <summary>
    /// The eval over <paramref name="settings"/>, the DOCLENS_* settings it reads in place of the environment, with the
    /// fixture's own data directory, which holds no model file, in place of this machine's.
    /// </summary>
    private async Task<(int Exit, string Output, string Error)> Eval(Func<string, string?> settings, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await Composition.Evaluation(name => name == "DOCLENS_DATA_DIR" ? _fixture.DataDir : settings(name), _fixture.DataDir)
            .RunAsync(args, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private string Name => Path.GetFileName(_fixture.FixtureDir);

    [Fact]
    public async Task TheTinyFixture_ScoresAsWorkedOutByHand_InOneTablePerConfiguration()
    {
        var (exit, output, error) = await Eval(_fixture.FixtureDir);

        exit.Should().Be(EvalCommand.Passed, error);
        error.Should().BeEmpty();
        var lines = Lines(output);
        lines[0].Should().Be($"doclens eval {Name}: 4 questions, 10 searches per configuration");
        lines[1].Should().Be($"corpus {_fixture.Root}");
        lines[2].Should().Be($"pieces cut by {PlainCut}; no embedding model");
        lines[3].Should().StartWith("keyword: page size 20, first index ").And.Contain(" ms, peak working set ").And.EndWith(" MiB");
        lines[4].Should().Be("kind         searches   recall@8  recall@20      mrr  ndcg@10   p50 ms   p95 ms");
        // Latency is the machine's; the quality columns are the fixture's.
        lines[5..9].Select(line => line[..61]).Should().Equal(
            "question            4     1.0000     1.0000   1.0000   1.0000",
            "reworded            3     1.0000     1.0000   1.0000   1.0000",
            "misspelled          3     0.6667     0.6667   0.6667   0.6667",
            "overall            10     0.9000     0.9000   0.9000   0.9000");
        lines[9].Should().Be("no hit: key misspelled");
        lines[10].Should().StartWith("fuzzy: page size 20, first index ", "both ran over pieces cut one way, said once");
        lines[11].Should().Be(lines[4]);
        lines[12..16].Select(line => line[..61]).Should().Equal(
            "question            4     1.0000     1.0000   1.0000   1.0000",
            "reworded            3     1.0000     1.0000   1.0000   1.0000",
            "misspelled          3     1.0000     1.0000   0.8333   0.8770",
            "overall            10     1.0000     1.0000   0.9500   0.9631");
        lines[16].Should().Be("no hit: none");
        lines[17..].Should().Equal(
            $"vector: skipped, {NoEmbeddingModel}",
            $"hybrid: skipped, {NoEmbeddingModel}",
            $"hybrid+rerank: skipped, {NoEmbeddingModel}");
        Directory.EnumerateFileSystemEntries(_fixture.DataDir).Should().BeEmpty("each run's index goes with the run");
    }

    [Fact]
    public async Task Json_IsOneObject_HoldingEveryMetric()
    {
        var (exit, output, error) = await Eval(_fixture.FixtureDir, "--json");

        exit.Should().Be(EvalCommand.Passed, error);
        var report = TestCorpus.ParseJson(output);
        report["fixture"]!.Value<string>().Should().Be(Name);
        report["questions"]!.Value<int>().Should().Be(4);
        report["configurations"]!.Select(c => c["name"]!.Value<string>()).Should().Equal("keyword", "fuzzy");
        var keyword = report["configurations"]![0]!;
        keyword["cut"]!.Value<string>().Should().Be(PlainCut);
        keyword["model"]!.Type.Should().Be(JTokenType.Null);
        keyword["pageSize"]!.Value<int>().Should().Be(20);
        keyword["noHit"]!.Values<string>().Should().Equal("key misspelled");
        var kinds = (JObject)keyword["kinds"]!;
        kinds.Properties().Select(p => p.Name).Should().Equal("question", "reworded", "misspelled", "overall");
        Quality(kinds["question"]!).Should().Equal(4, 1, 1, 1, 1);
        Quality(kinds["misspelled"]!).Should().Equal(3, 0.6667, 0.6667, 0.6667, 0.6667);
        Quality(kinds["overall"]!).Should().Equal(10, 0.9, 0.9, 0.9, 0.9);
        kinds["overall"]!["latencyP95Ms"]!.Value<double>().Should().BeGreaterThanOrEqualTo(kinds["overall"]!["latencyP50Ms"]!.Value<double>());
        var fuzzy = report["configurations"]![1]!;
        fuzzy["noHit"]!.Values<string>().Should().BeEmpty();
        Quality(fuzzy["kinds"]!["misspelled"]!).Should().Equal(3, 1, 1, 0.8333, 0.877);
        Quality(fuzzy["kinds"]!["overall"]!).Should().Equal(10, 1, 1, 0.95, 0.9631);
        fuzzy["cutShort"]!.Value<int>().Should().Be(0);
        report["skipped"]!.Select(s => s["name"]!.Value<string>()).Should().Equal("vector", "hybrid", "hybrid+rerank");
        report["skipped"]![0]!["why"]!.Value<string>().Should().Be(NoEmbeddingModel);
    }

    private static double[] Quality(JToken row) => new[] { "searches", "recall@8", "recall@20", "mrr", "ndcg@10" }
        .Select(name => row[name]!.Value<double>()).ToArray();

    [Fact]
    public async Task AWrittenBaseline_HoldsTheNextRun_AndOneSetHigher_FailsIt()
    {
        var file = Path.Combine(_fixture.FixtureDir, "baselines", "tiny.json");

        var written = await Eval(_fixture.FixtureDir, "--write-baseline", file);
        written.Exit.Should().Be(EvalCommand.Passed, written.Error);
        Lines(written.Output)[^1].Should().Be($"baseline written to {file}");

        var held = await Eval(_fixture.FixtureDir, "--baseline", file);
        held.Exit.Should().Be(EvalCommand.Passed, held.Error);
        Lines(held.Output)[^1].Should().Be($"baseline {file}: held for keyword, fuzzy, every quality metric within 0.005 (or one search, with a model) of it");
        var setup = TestCorpus.ParseJson(File.ReadAllText(file))["setups"]!.Should().ContainSingle().Subject;
        setup["cut"]!.Value<string>().Should().Be(PlainCut);
        setup["model"]!.Type.Should().Be(JTokenType.Null);
        setup["configurations"]!.Select(c => ((JProperty)c).Name).Should()
            .Equal(new[] { "keyword", "fuzzy" }, "a skipped configuration has no baseline");

        File.WriteAllText(file, File.ReadAllText(file).Replace("\"mrr\": 0.95", "\"mrr\": 0.96", StringComparison.Ordinal));
        var failed = await Eval(_fixture.FixtureDir, "--baseline", file, "--json");
        failed.Exit.Should().Be(EvalCommand.Regressed, failed.Error);
        var baseline = TestCorpus.ParseJson(failed.Output)["baseline"]!;
        baseline["file"]!.Value<string>().Should().Be(file);
        baseline["regressions"]!.Values<string>().Should().Equal("fuzzy overall mrr: 0.9500, baseline 0.9600");
    }

    /// <summary>
    /// A baseline measured over pieces cut by a model's tokens, held to a run with no model: the run is reported, nothing
    /// is compared, and the exit code is one of its own. Writing to that file then keeps both setups.
    /// </summary>
    [Fact]
    public async Task ABaselineOfPiecesCutAnotherWay_IsNotCompared_AndExits3()
    {
        var file = Path.Combine(_fixture.FixtureDir, "tiny.json");
        (await Eval(_fixture.FixtureDir, "--write-baseline", file)).Exit.Should().Be(EvalCommand.Passed);
        const string modelCut = "the tokens of small (0123), at most 400 a piece within a window of 512";
        File.WriteAllText(file, File.ReadAllText(file).Replace(PlainCut, modelCut, StringComparison.Ordinal)
            .Replace("\"model\": null", "\"model\": \"small\"", StringComparison.Ordinal));

        var (exit, output, error) = await Eval(_fixture.FixtureDir, "--baseline", file, "--json");

        exit.Should().Be(EvalCommand.NotComparable);
        var why = $"keyword, fuzzy ran over pieces cut by {PlainCut}; no embedding model. The baseline was measured over pieces cut by "
            + $"{modelCut}; embedded by small. Nothing was compared; --write-baseline adds this run's setup to the file";
        error.Should().Be($"doclens eval: {file}: {why}\n");
        var report = TestCorpus.ParseJson(output);
        report["configurations"]!.Should().HaveCount(2, "what was measured is still reported");
        report["baseline"]!["notComparable"]!.Value<string>().Should().Be(why);

        (await Eval(_fixture.FixtureDir, "--write-baseline", file)).Exit.Should().Be(EvalCommand.Passed);
        TestCorpus.ParseJson(File.ReadAllText(file))["setups"]!.Select(s => s["cut"]!.Value<string>()).Should().Equal(PlainCut, modelCut);
        (await Eval(_fixture.FixtureDir, "--baseline", file)).Exit.Should().Be(EvalCommand.Passed, "the file now holds this run's own setup");
    }

    /// <summary>With a folder to keep, the index and vectors stay there for the next run, which scores the same.</summary>
    [Fact]
    public async Task ADataFolder_KeepsWhatTheRunsMade()
    {
        var data = Path.Combine(_fixture.FixtureDir, "kept");

        var first = await Eval(_fixture.FixtureDir, "--data", data, "--json");
        var indexes = Directory.GetFiles(data, "index.*.db", SearchOption.AllDirectories);
        var second = await Eval(_fixture.FixtureDir, "--data", data, "--json");

        first.Exit.Should().Be(EvalCommand.Passed, first.Error);
        second.Exit.Should().Be(EvalCommand.Passed, second.Error);
        indexes.Should().ContainSingle("both configurations cut one way, so they share one index");
        Directory.GetFiles(data, "index.*.db", SearchOption.AllDirectories).Should().Equal(indexes);
        foreach (var run in new[] { first, second })
        {
            var report = TestCorpus.ParseJson(run.Output);
            report["data"]!.Value<string>().Should().Be(data);
            Quality(report["configurations"]![0]!["kinds"]!["overall"]!).Should().Equal(10, 0.9, 0.9, 0.9, 0.9);
        }
    }

    [Fact]
    public async Task ACorpusElsewhere_IsScoredWithTheFixturesGold()
    {
        var goldOnly = Path.Combine(_fixture.DataDir, "gold-only");
        Directory.CreateDirectory(goldOnly);
        File.Copy(Path.Combine(_fixture.FixtureDir, "gold.json"), Path.Combine(goldOnly, "gold.json"));

        var (exit, output, error) = await Eval(goldOnly, "--corpus", _fixture.Root, "--json");

        exit.Should().Be(EvalCommand.Passed, error);
        var report = TestCorpus.ParseJson(output);
        report["fixture"]!.Value<string>().Should().Be("gold-only");
        report["corpus"]!.Value<string>().Should().Be(_fixture.Root);
        Quality(report["configurations"]![0]!["kinds"]!["overall"]!).Should().Equal(10, 0.9, 0.9, 0.9, 0.9);

        var withoutCorpus = await Eval(goldOnly);
        withoutCorpus.Exit.Should().Be(EvalCommand.CannotRun);
        withoutCorpus.Error.Should().Be($"doclens eval: no corpus folder at {Path.Combine(goldOnly, "corpus")}\n");
    }

    [Fact]
    public async Task TheIncludeAndExcludeGlobs_AreTheConfigurationsOwn()
    {
        var included = await Eval(name => name == "DOCLENS_INCLUDE" ? "**/*.md" : null, _fixture.FixtureDir);
        var excluded = await Eval(name => name == "DOCLENS_EXCLUDE" ? "**/notes.txt" : null, _fixture.FixtureDir);

        foreach (var (exit, output, error) in new[] { included, excluded })
        {
            exit.Should().Be(EvalCommand.CannotRun);
            output.Should().BeEmpty();
            error.Should().Be("doclens eval: question 'key': the corpus holds no document 'notes.txt'\n");
        }
    }

    [Fact]
    public async Task AQuoteTheCorpusDoesNotHold_Exits2_NamingTheQuestion()
    {
        var gold = Path.Combine(_fixture.FixtureDir, "gold.json");
        File.WriteAllText(gold, File.ReadAllText(gold).Replace("at number twelve", "at number ten", StringComparison.Ordinal));

        var (exit, output, error) = await Eval(_fixture.FixtureDir);

        exit.Should().Be(EvalCommand.CannotRun);
        output.Should().BeEmpty();
        error.Should().Be("doclens eval: question 'key': notes.txt does not hold the quote \"The spare key is with the neighbour at number ten.\"\n");
    }

    [Fact]
    public async Task UnreadableGoldOrBaseline_Exits2_BeforeAnyRun()
    {
        var gold = Path.Combine(_fixture.FixtureDir, "gold.json");
        var missingBaseline = Path.Combine(_fixture.FixtureDir, "none.json");

        var noBaseline = await Eval(_fixture.FixtureDir, "--baseline", missingBaseline);
        noBaseline.Exit.Should().Be(EvalCommand.CannotRun);
        noBaseline.Error.Should().Be($"doclens eval: no baseline file at {missingBaseline}\n");

        File.WriteAllText(gold, "{ \"questions\": [ ");
        var badGold = await Eval(_fixture.FixtureDir);
        badGold.Exit.Should().Be(EvalCommand.CannotRun);
        badGold.Error.Should().StartWith($"doclens eval: {gold} is not JSON: ");

        File.Delete(gold);
        var noGold = await Eval(_fixture.FixtureDir);
        noGold.Exit.Should().Be(EvalCommand.CannotRun);
        noGold.Error.Should().Be($"doclens eval: no gold file at {gold}\n");
        Directory.EnumerateFileSystemEntries(_fixture.DataDir).Should().BeEmpty("nothing was indexed");
    }

    [Theory]
    [InlineData("no fixture directory")]
    [InlineData("no fixture directory", "--json")]
    [InlineData("one fixture directory, not two (a, b)", "a", "b")]
    [InlineData("unknown option --verbose", "a", "--verbose")]
    [InlineData("--baseline needs a path after it", "a", "--baseline")]
    [InlineData("--write-baseline needs a path after it", "a", "--write-baseline", "--json")]
    [InlineData("--corpus is given twice", "a", "--corpus", "x", "--corpus", "y")]
    [InlineData("--configurations needs a path after it", "a", "--configurations")]
    [InlineData("--data needs a path after it", "a", "--data")]
    [InlineData("--only needs a comma-separated list of configuration names after it", "a", "--only", "--json")]
    [InlineData("--only names no configuration", "a", "--only", ", ,")]
    public async Task ACommandLineThatStatesNoRun_Exits2_WithTheProblemAndTheUsageLine(string problem, params string[] args)
    {
        var (exit, output, error) = await Eval(args);

        exit.Should().Be(EvalCommand.CannotRun);
        output.Should().BeEmpty();
        Lines(error).Should().Equal($"doclens eval: {problem}", EvalCommand.Usage);
    }
}
