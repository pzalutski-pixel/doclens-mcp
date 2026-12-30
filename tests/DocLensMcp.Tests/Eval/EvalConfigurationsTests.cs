using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// doclens eval's further configurations: --configurations adds named sets of DOCLENS_* settings to its own, --only runs
// a subset, and a configuration that needs a model which is not on disk is skipped, saying why, never failed. Over the
// tiny fixture, whose keyword scores (overall 0.9 on every metric) EvalCommandTests works out by hand.
public sealed class EvalConfigurationsTests : IDisposable
{
    private readonly TestCorpus _fixture = TestCorpus.CopyEvalFixture("tiny");

    public void Dispose() => _fixture.Dispose();

    private async Task<(int Exit, string Output, string Error)> Eval(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await Composition.Evaluation(name => name == "DOCLENS_DATA_DIR" ? _fixture.DataDir : null, _fixture.DataDir).RunAsync(args, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>A configurations file holding <paramref name="json"/>, written with single quotes for double.</summary>
    private string File(string json)
    {
        var path = Path.Combine(_fixture.FixtureDir, "configurations.json");
        System.IO.File.WriteAllText(path, TestCorpus.Compact(json));
        return path;
    }

    private static IEnumerable<string?> Names(JToken report, string list) => report[list]!.Select(c => c["name"]!.Value<string>());

    [Fact]
    public async Task Only_RunsTheConfigurationsItNames_InTheirOrder()
    {
        var (exit, output, error) = await Eval(_fixture.FixtureDir, "--only", "fuzzy,keyword", "--json");

        exit.Should().Be(EvalCommand.Passed, error);
        var report = TestCorpus.ParseJson(output);
        Names(report, "configurations").Should().Equal("keyword", "fuzzy");
        Names(report, "skipped").Should().BeEmpty();
    }

    [Fact]
    public async Task AConfigurationsFile_AddsNamedSettings_AndOneThatNeedsAMissingModel_IsSkipped()
    {
        var file = File("""
            { 'configurations': [
                { 'name': 'plain', 'settings': { 'DOCLENS_SEARCH_WEIGHTS': 'keyword:1,fuzzy:0,vector:0' } },
                { 'name': 'm3', 'settings': { 'DOCLENS_SEARCH_WEIGHTS': 'vector:0', 'DOCLENS_RERANK': 'local',
                    'DOCLENS_RERANK_MODEL': 'bge-reranker-v2-m3' } } ] }
            """);

        var (exit, output, error) = await Eval(_fixture.FixtureDir, "--configurations", file, "--only", "plain,m3", "--json");

        exit.Should().Be(EvalCommand.Passed, error);
        var report = TestCorpus.ParseJson(output);
        Names(report, "configurations").Should().Equal("plain");
        var overall = report["configurations"]![0]!["kinds"]!["overall"]!;
        new[] { "recall@8", "recall@20", "mrr", "ndcg@10" }.Select(m => overall[m]!.Value<double>())
            .Should().Equal(new[] { 0.9, 0.9, 0.9, 0.9 }, "keyword search alone, as the keyword configuration scores");
        Names(report, "skipped").Should().Equal("m3");
        report["skipped"]![0]!["why"]!.Value<string>().Should().Be(
            $"it reranks, and needs the reranker: bge-reranker-v2-m3-Q8_0.gguf is not downloaded yet; {ModelStore.Fetch} downloads it");
    }

    /// <summary>
    /// The eval reads the model where the server reads it, the data directory's models folder, although each run's index is
    /// elsewhere: a file there of the wrong size is the reason it gives.
    /// </summary>
    [Fact]
    public async Task TheModel_IsReadFromTheServersDataDirectory()
    {
        var models = Path.Combine(_fixture.DataDir, "models");
        Directory.CreateDirectory(models);
        System.IO.File.WriteAllText(Path.Combine(models, "bge-small-en-v1.5-f16.gguf"), "short");

        var (exit, output, error) = await Eval(_fixture.FixtureDir, "--only", "vector", "--json");

        exit.Should().Be(EvalCommand.Passed, error);
        TestCorpus.ParseJson(output)["skipped"]![0]!["why"]!.Value<string>().Should().Be(
            "its vector list needs the embedding model: the file is 5 bytes and the profile's is 67308128");
    }

    [Fact]
    public async Task ABaseline_IsHeldOverTheConfigurationsBothHold()
    {
        var baseline = Path.Combine(_fixture.FixtureDir, "tiny.json");
        (await Eval(_fixture.FixtureDir, "--write-baseline", baseline)).Exit.Should().Be(EvalCommand.Passed);

        var (exit, output, error) = await Eval(_fixture.FixtureDir, "--baseline", baseline, "--only", "fuzzy,hybrid");

        exit.Should().Be(EvalCommand.Passed, error);
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^2..].Should().Equal(
            $"hybrid: skipped, {EvalCommandTests.NoEmbeddingModel}",
            $"baseline {baseline}: held for fuzzy, every quality metric within 0.005 (or one search, with a model) of it");
    }

    [Theory]
    [InlineData("--only names 'semantic', not one of keyword, fuzzy, vector, hybrid, hybrid+rerank", "--only", "keyword,semantic")]
    [InlineData("{0} names 'hybrid' as one configuration and another",
        "--configurations", "{ 'configurations': [ { 'name': 'hybrid', 'settings': { } } ] }")]
    [InlineData("{0} has a configuration whose \"name\" is not 1 to 64 letters, digits and -_+.",
        "--configurations", "{ 'configurations': [ { 'name': 'two words', 'settings': { } } ] }")]
    [InlineData("{0} configuration 'x' sets 'DOCLENS_SEARCH_WEIGHT', which is not a setting it may set",
        "--configurations", "{ 'configurations': [ { 'name': 'x', 'settings': { 'DOCLENS_SEARCH_WEIGHT': 'vector:2' } } ] }")]
    [InlineData("{0} configuration 'x' sets 'DOCLENS_DATA_DIR', which is not a setting it may set",
        "--configurations", "{ 'configurations': [ { 'name': 'x', 'settings': { 'DOCLENS_DATA_DIR': 'elsewhere' } } ] }")]
    [InlineData("{0} configuration 'x' gives DOCLENS_MAX_RESULTS a value that is not a string",
        "--configurations", "{ 'configurations': [ { 'name': 'x', 'settings': { 'DOCLENS_MAX_RESULTS': 20 } } ] }")]
    [InlineData("{0} configuration 'x': DOCLENS_SEARCH_WEIGHTS='vector:much' gives vector the weight 'much', which is not a number from 0 to 1000; using keyword:1,fuzzy:1,vector:1",
        "--configurations", "{ 'configurations': [ { 'name': 'x', 'settings': { 'DOCLENS_SEARCH_WEIGHTS': 'vector:much' } } ] }")]
    [InlineData("{0} holds no \"configurations\" array", "--configurations", "{ 'configurations': { } }")]
    public async Task AConfigurationThatCannotBeRun_Exits2_BeforeAnyRun(string problem, string option, string value)
    {
        var path = option == "--configurations" ? File(value) : null;

        var (exit, output, error) = await Eval(_fixture.FixtureDir, option, path ?? value);

        exit.Should().Be(EvalCommand.CannotRun);
        output.Should().BeEmpty();
        error.Should().Be($"doclens eval: {string.Format(System.Globalization.CultureInfo.InvariantCulture, problem, path)}\n");
        Directory.EnumerateFileSystemEntries(_fixture.DataDir).Should().BeEmpty("nothing was indexed");
    }

    [Fact]
    public async Task AConfigurationsFileThatIsNotThere_Exits2()
    {
        var missing = Path.Combine(_fixture.FixtureDir, "none.json");

        var (exit, _, error) = await Eval(_fixture.FixtureDir, "--configurations", missing);

        exit.Should().Be(EvalCommand.CannotRun);
        error.Should().Be($"doclens eval: no configurations file at {missing}\n");
    }
}
