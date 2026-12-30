using System.Text.Json.Nodes;
using FluentAssertions;

namespace DocLensMcp.Tests;

// A baseline holds each configuration's quality metrics per kind of search, for each way its pieces were cut and
// embedded. A run holds up when no metric falls below the baseline of its own setup by more than 0.005, or one search with a model, and is not
// compared with another setup's; latency and memory are reported and never compared.
public sealed class EvalBaselineTests
{
    private static KindScore Score(double recall, double recall20 = 1, double mrr = 1, double ndcg = 1, double p50 = 1, double p95 = 2) =>
        new(4, recall, recall20, mrr, ndcg, p50, p95);

    private static readonly PieceSetup _plain = new("approximate tokens, at most 400 a piece", null);
    private static readonly PieceSetup _small = new("the tokens of small, at most 400 a piece within a window of 512", "small");

    private static EvalReport Report(KindScore overall, int pageSize = 20, KindScore? misspelled = null, double firstIndexMs = 100,
        PieceSetup? setup = null)
    {
        var kinds = new Dictionary<string, KindScore>(StringComparer.Ordinal) { [QueryKinds.Overall] = overall };
        if (misspelled != null)
            kinds[QueryKinds.Misspelled] = misspelled;
        return new EvalReport("tiny", "corpus", 4,
            new[] { new ConfigurationScore("keyword", setup ?? _plain, pageSize, firstIndexMs, firstIndexMs, 1 << 20, kinds, Array.Empty<string>()) },
            Array.Empty<SkippedConfiguration>());
    }

    private static readonly EvalBaseline _baseline =
        EvalBaseline.Of(Report(Score(0.5, recall20: 0.25, mrr: 0.75, ndcg: 0.6), misspelled: Score(0.4)));

    [Fact]
    public void TheSameScores_HoldUp_WhateverTheLatencyAndMemory()
    {
        var slower = Report(Score(0.5, recall20: 0.25, mrr: 0.75, ndcg: 0.6, p50: 900, p95: 4000), misspelled: Score(0.4),
            firstIndexMs: 99_000);

        _baseline.RegressionsIn(slower).Should().BeEmpty();
    }

    [Fact]
    public void AMetricThatFalls_IsARegression_NamingConfigurationKindAndMetric()
    {
        var worse = Report(Score(0.5, recall20: 0.25, mrr: 0.70, ndcg: 0.6), misspelled: Score(0.3));

        _baseline.RegressionsIn(worse).Should().Equal(
            "keyword misspelled recall@8: 0.3000, baseline 0.4000",
            "keyword overall mrr: 0.7000, baseline 0.7500");
    }

    [Fact]
    public void AFallOfExactlyTheTolerance_HoldsUp_AndAnyMore_DoesNot()
    {
        var atTheEdge = Report(Score(0.495, recall20: 0.245, mrr: 0.745, ndcg: 0.595), misspelled: Score(0.395));
        var pastTheEdge = Report(Score(0.4949, recall20: 0.25, mrr: 0.75, ndcg: 0.6), misspelled: Score(0.4));

        _baseline.RegressionsIn(atTheEdge).Should().BeEmpty("0.005 below is within the tolerance");
        _baseline.RegressionsIn(pastTheEdge).Should().Equal("keyword overall recall@8: 0.4949, baseline 0.5000");
    }

    /// <summary>
    /// With an embedding model a run on another processor may place one piece otherwise, so a metric over four searches may
    /// fall by a quarter, one search's worth, and no further; without a model it may not.
    /// </summary>
    [Fact]
    public void WithAModel_AMetricMayFallByOneSearch_AndNoFurther()
    {
        var baseline = EvalBaseline.Of(Report(Score(0.75), setup: _small));

        baseline.RegressionsIn(Report(Score(0.5), setup: _small)).Should().BeEmpty();
        baseline.RegressionsIn(Report(Score(0.49), setup: _small)).Should().Equal("keyword overall recall@8: 0.4900, baseline 0.7500");
        EvalBaseline.Of(Report(Score(0.75))).RegressionsIn(Report(Score(0.5))).Should().Equal("keyword overall recall@8: 0.5000, baseline 0.7500");
    }

    [Fact]
    public void ABetterScore_HoldsUp()
    {
        _baseline.RegressionsIn(Report(Score(0.9, recall20: 0.9, mrr: 0.9, ndcg: 0.9), misspelled: Score(0.9))).Should().BeEmpty();
    }

    [Fact]
    public void AKindTheBaselineHoldsAndTheRunDoesNot_IsARegression()
    {
        _baseline.RegressionsIn(Report(Score(0.5, recall20: 0.25, mrr: 0.75, ndcg: 0.6)))
            .Should().Equal("keyword misspelled: in the baseline, no such searches now");
    }

    /// <summary>A configuration skipped for want of a model, or not asked for, is not in the run, and is not compared.</summary>
    [Fact]
    public void OnlyTheConfigurationsBothHold_AreCompared()
    {
        var skipped = new EvalReport("tiny", "corpus", 4, Array.Empty<ConfigurationScore>(),
            new[] { new SkippedConfiguration("keyword", "its vector list needs the embedding model: it is not downloaded") });

        _baseline.RegressionsIn(skipped).Should().BeEmpty();
        _baseline.ComparedIn(skipped).Should().BeEmpty();
        _baseline.ComparedIn(Report(Score(0.5), misspelled: Score(0.4))).Should().Equal("keyword");
        var other = Report(Score(0.1)) with
        {
            Configurations = new[] { Report(Score(0.1)).Configurations[0] with { Name = "hybrid" } }
        };
        _baseline.RegressionsIn(other).Should().BeEmpty("a configuration the baseline does not hold is measured, not compared");
        _baseline.NotComparable(other).Should().BeNull();
        _baseline.NotComparable(skipped).Should().BeNull();
    }

    /// <summary>A lower score over other pieces is no fall: it is refused, naming both setups, and no metric is compared.</summary>
    [Fact]
    public void ARunOverPiecesCutAnotherWay_IsNotCompared()
    {
        var worse = Report(Score(0.1), misspelled: Score(0.1), setup: _small);

        _baseline.NotComparable(worse).Should().Be(
            "keyword ran over pieces cut by the tokens of small, at most 400 a piece within a window of 512; embedded by small. "
            + "The baseline was measured over pieces cut by approximate tokens, at most 400 a piece; no embedding model. "
            + "Nothing was compared; --write-baseline adds this run's setup to the file");
        _baseline.ComparedIn(worse).Should().BeEmpty();
        _baseline.RegressionsIn(worse).Should().BeEmpty();
        _baseline.NotComparable(Report(Score(0.1), setup: _plain with { Model = "small" })).Should()
            .NotBeNull("the same pieces with vectors are another setup");
    }

    [Fact]
    public void ABaselineOfTwoSetups_HoldsEachRunToItsOwn()
    {
        var both = _baseline.With(EvalBaseline.Of(Report(Score(0.9), misspelled: Score(0.8), setup: _small)));

        both.Setups.Select(s => s.Setup).Should().Equal(_plain, _small);
        both.RegressionsIn(Report(Score(0.5, recall20: 0.25, mrr: 0.75, ndcg: 0.6), misspelled: Score(0.4))).Should().BeEmpty();
        both.RegressionsIn(Report(Score(0.5), misspelled: Score(0.8), setup: _small)).Should()
            .Equal("keyword overall recall@8: 0.5000, baseline 0.9000");
        both.NotComparable(Report(Score(0.5), setup: _small)).Should().BeNull();
    }

    [Fact]
    public void WritingASetupAgain_ReplacesItAlone()
    {
        var both = _baseline.With(EvalBaseline.Of(Report(Score(0.9), setup: _small)));

        var again = both.With(EvalBaseline.Of(Report(Score(0.7), setup: _plain)));

        again.Setups.Select(s => s.Setup).Should().Equal(_plain, _small);
        again.Setups[0].Configurations["keyword"].Kinds.Keys.Should().Equal(new[] { "overall" }, "the setup is the new run's, whole");
        again.Setups[0].Configurations["keyword"].Kinds["overall"]["recall@8"].Should().Be(0.7);
        again.Setups[1].Configurations["keyword"].Kinds["overall"]["recall@8"].Should().Be(0.9);
    }

    [Fact]
    public void ARunAtAnotherPageSize_CannotBeCompared()
    {
        var compare = () => _baseline.RegressionsIn(Report(Score(0.5), pageSize: 8, misspelled: Score(0.4)));

        compare.Should().Throw<EvalStoppedException>().Which.Message.Should().Be(
            "keyword was measured at page size 20 for the baseline and at 8 now (DOCLENS_MAX_RESULTS); "
            + "write the baseline again to compare at this page size");
    }

    [Fact]
    public void ABaseline_ReadsBackAsWritten_RoundedToFourPlaces()
    {
        var written = EvalBaseline.Of(Report(Score(2.0 / 3), misspelled: Score(0.4))).ToJson();

        var read = EvalBaseline.Parse(JsonNode.Parse(written), "tiny.json");

        read.Fixture.Should().Be("tiny");
        var (setup, configurations) = read.Setups.Should().ContainSingle().Subject;
        setup.Should().Be(_plain);
        configurations.Keys.Should().Equal("keyword");
        configurations["keyword"].PageSize.Should().Be(20);
        configurations["keyword"].Kinds.Keys.Should().BeEquivalentTo("misspelled", "overall");
        configurations["keyword"].Kinds["overall"]["recall@8"].Should().Be(0.6667);
        configurations["keyword"].Kinds["overall"]["ndcg@10"].Should().Be(1);
        written.Should().Contain("\"recall@20\": 1,").And.NotContain("latency").And.NotContain("Bytes");
    }

    [Fact]
    public void ABaselineMissingAMetric_IsRefused()
    {
        var parse = () => EvalBaseline.Parse(JsonNode.Parse("""
            { "setups": [ { "cut": "words", "model": null, "configurations":
                { "keyword": { "pageSize": 20, "kinds": { "overall": { "recall@8": 1, "recall@20": 1, "mrr": 1 } } } } } ] }
            """), "tiny.json");

        parse.Should().Throw<EvalStoppedException>().Which.Message.Should().Be("tiny.json: configuration 'keyword', kind 'overall': no \"ndcg@10\" number");
    }

    [Theory]
    [InlineData("""{ "configurations": { "keyword": { "pageSize": 20, "kinds": { } } } }""",
        "tiny.json holds no \"setups\" array, so it does not say how the pieces it was measured with were cut; "
        + "delete it and write it again with --write-baseline")]
    [InlineData("""{ "setups": [ { "model": null, "configurations": { } } ] }""",
        "tiny.json: setup 1 needs a \"cut\" text and a \"configurations\" object")]
    [InlineData("""{ "setups": [ { "cut": "words", "configurations": { } }, { "cut": "words", "configurations": { } } ] }""",
        "tiny.json holds two setups of words; no embedding model")]
    public void ABaselineThatDoesNotSayWhatItWasMeasuredWith_IsRefused(string json, string problem)
    {
        var parse = () => EvalBaseline.Parse(JsonNode.Parse(json), "tiny.json");

        parse.Should().Throw<EvalStoppedException>().Which.Message.Should().Be(problem);
    }
}
