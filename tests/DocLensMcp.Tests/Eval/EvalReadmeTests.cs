using System.Globalization;
using FluentAssertions;

namespace DocLensMcp.Tests;

// eval/README.md shows what the committed baselines hold: one table of the fixtures without an embedding model and one
// with the default model, each cell a configuration's overall recall@8, MRR and nDCG@10. A baseline written again moves
// its row, and the failure here prints the tables as they should be.
public sealed class EvalReadmeTests
{
    private static string EvalDir => Path.Combine(TestCorpus.RepoRoot, "eval");

    /// <summary>The public fixtures, those with their documents here before the fetched ones, each by name.</summary>
    private static IEnumerable<string> Fixtures() => new[] { "fixtures", "fetched" }
        .SelectMany(folder => Directory.GetDirectories(Path.Combine(EvalDir, folder)).Order(StringComparer.Ordinal));

    private static EvalBaseline Baseline(string fixture) =>
        EvalBaseline.Read(Path.Combine(EvalDir, "baselines", Path.GetFileName(fixture) + ".json"));

    [Theory]
    [InlineData(null, "keyword", "fuzzy")]
    [InlineData("bge-small-en-v1.5", "keyword", "fuzzy", "vector", "hybrid")]
    public void TheResultsTables_AreTheBaselines(string? model, params string[] configurations)
    {
        var rows = new List<string>
        {
            $"| Fixture | Questions | {string.Join(" | ", configurations.Select(c => $"`{c}`"))} |",
            $"|---|---|{string.Concat(configurations.Select(_ => "---|"))}"
        };
        foreach (var fixture in Fixtures())
        {
            var questions = GoldSet.Load(Path.Combine(fixture, "gold.json")).Questions.Count;
            var measured = Baseline(fixture).Setups.Single(s => s.Setup.Model == model).Configurations;
            measured.Keys.Should().Equal(configurations, $"{fixture}'s baseline holds what eval/run.sh measures");
            var cells = configurations.Select(c => string.Join(" / ", new[] { "recall@8", "mrr", "ndcg@10" }
                .Select(metric => measured[c].Kinds[QueryKinds.Overall][metric].ToString("F2", CultureInfo.InvariantCulture))));
            rows.Add($"| `{Path.GetFileName(fixture)}` | {questions} | {string.Join(" | ", cells)} |");
        }

        File.ReadAllText(Path.Combine(EvalDir, "README.md")).Should().Contain(string.Join("\n", rows),
            "eval/README.md shows the baselines; after eval/run.sh --write, put this table in place of its own");
    }

    /// <summary>Each fixture's baseline was measured over one cut without a model and one with it, so a run on any machine finds its own.</summary>
    [Fact]
    public void EveryBaseline_HoldsBothSetups_CutTheSameWayAcrossFixtures()
    {
        var setups = Fixtures().Select(f => Baseline(f).Setups.Select(s => s.Setup).ToList()).ToList();

        setups.Should().AllSatisfy(s => s.Should().Equal(setups[0]));
        setups[0].Select(s => s.Model).Should().Equal(null, "bge-small-en-v1.5");
        setups[0][0].Cut.Should().Be(PieceSizing.Approximate.Cut);
    }

    /// <summary>What eval/run.sh fetches is a full commit of a public repository and named files of it, never a branch or the whole.</summary>
    [Fact]
    public void AFetchedCorpus_IsPinnedToACommit()
    {
        foreach (var fixture in Directory.GetDirectories(Path.Combine(EvalDir, "fetched")))
        {
            var lines = File.ReadAllLines(Path.Combine(fixture, "corpus")).Select(l => l.Trim()).ToList();
            lines.Should().ContainSingle(l => l.StartsWith("repository = https://", StringComparison.Ordinal));
            lines.Should().ContainSingle(l => l.StartsWith("commit = ", StringComparison.Ordinal))
                .Which.Should().MatchRegex("^commit = [0-9a-f]{40}$");
            lines.Should().Contain(l => l.StartsWith("files = /", StringComparison.Ordinal));
        }
    }
}
