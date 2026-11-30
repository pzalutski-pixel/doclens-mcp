using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// One class per repository, against the loaded scheduler fixture: exact rows,
/// exact counts, exact order, read from each repository directly rather than
/// through a tool.
/// </summary>
public abstract class RepositoryTestBase : IAsyncLifetime
{
    // private protected: the helper types are internal, and only the repository
    // test classes in this assembly derive from this base.
    private protected TestCorpus Corpus { get; private set; } = null!;
    private protected TestTools Tools { get; private set; } = null!;
    private protected OpenedCorpus Open => Tools.Corpus;

    public async Task InitializeAsync()
    {
        Corpus = TestCorpus.Copy();
        Tools = await Corpus.LoadedAsync();
    }

    public Task DisposeAsync()
    {
        Tools.Dispose();
        Corpus.Dispose();
        return Task.CompletedTask;
    }

    private protected UnitRow Unit(string sourceId, string heading) =>
        Open.Units.LiveInSource(sourceId).Single(u => u.HeadingPath == heading);
}

public class SourceRepositoryTests : RepositoryTestBase
{
    [Fact]
    public void AllLive_IsEveryIndexedSource_ById()
    {
        Open.Sources.AllLive().Select(s => s.Id).Should()
            .Equal("docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");
        Open.Sources.CountLive().Should().Be(4);
    }

    [Fact]
    public void FindLive_ReturnsTheRowWithItsTitleAndConnector()
    {
        var source = Open.Sources.FindLive("docs/scheduler.md");
        source.Should().NotBeNull();
        source!.Title.Should().Be("Job Scheduler");
        source.Connector.Should().Be("filesystem");
        source.Removed.Should().BeFalse();
        source.LastVerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
        Open.Sources.FindLive("docs/nothing.md").Should().BeNull();
    }

    /// <summary>A source's warnings are what the last read of it said, counted once per source and by whether a format reads it.</summary>
    [Fact]
    public void Warnings_AreWhatTheLastReadSaid()
    {
        Open.Sources.CountLiveWithWarnings().Should().Be(0);

        Open.Sources.Upsert("docs/workers.md", "filesystem", null, "Workers", "mtime:1;size:1", "", "hash", "text/markdown", "{}", null,
            """["first problem","second problem"]""", "2026-09-19T00:00:00.000Z");

        Open.Sources.CountLiveWithWarnings().Should().Be(1);
        Open.Sources.CountLiveWithFormatWarnings(new[] { "text/markdown" }).Should().Be(1);
        Open.Sources.CountLiveWithFormatWarnings(new[] { "text/plain" }).Should().Be(0, "a source of a type no format reads has a reason of its own");
        Open.Sources.FindLive("docs/workers.md")!.Warnings.Should().Be("""["first problem","second problem"]""");
    }

    [Fact]
    public void MarkRemoved_HidesTheSourceFromTheLiveList()
    {
        Open.Sources.IsStillPresent("docs/history.md").Should().BeTrue();
        Open.Sources.MarkRemoved("docs/history.md", "2026-09-19T00:00:00.000Z");

        Open.Sources.IsStillPresent("docs/history.md").Should().BeFalse();
        Open.Sources.FindLive("docs/history.md").Should().BeNull();
        Open.Sources.Find("docs/history.md")!.LastVerifiedAt.Should().Be("2026-09-19T00:00:00.000Z", "a removed source keeps its row");
        Open.Sources.CountLive().Should().Be(3);
    }

    [Fact]
    public void TouchVerified_MovesOnlyTheVerificationStamp()
    {
        Open.Sources.TouchVerified("notes/glossary.md", "2026-09-20T08:00:00.000Z");
        Open.Sources.FindLive("notes/glossary.md")!.LastVerifiedAt.Should().Be("2026-09-20T08:00:00.000Z");
        Open.Sources.FindLive("docs/workers.md")!.LastVerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
    }
}

public class UnitRepositoryTests : RepositoryTestBase
{
    [Fact]
    public void LiveInSource_IsTheDocumentInReadingOrder()
    {
        Open.Units.LiveInSource("docs/scheduler.md").Select(u => u.HeadingPath).Should()
            .Equal("Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retries");
        Open.Units.LiveInSource("notes/glossary.md").Single().HeadingPath.Should().BeEmpty();
    }

    [Fact]
    public void Counts_AreTheWholeCorpus()
    {
        Open.Units.CountLive().Should().Be(10);
        Open.Units.LiveInSource("docs/workers.md").Count.Should().Be(3);
        Open.Units.LiveCountsBySource()["docs/workers.md"].Should().Be(3);
        Open.Units.RemovedInSource("docs/workers.md").Should().BeEmpty();
    }

    /// <summary>Each section with a heading once, with the lines it occupies from its heading on and how many pieces it holds.</summary>
    [Fact]
    public void LiveHeadings_AreTheHeadedSections_WithTheirLinesAndPieces()
    {
        var headings = Open.Units.LiveHeadings();
        headings.Count.Should().Be(9, "ten pieces, one per section, and the glossary has no heading");
        headings.Should().Contain(("docs/workers.md", "Workers", new LineRange(1, 1), 1, 0), "an empty section is its heading's line");
        headings.Should().Contain(("docs/workers.md", "Workers / Heartbeats", new LineRange(7, 9), 1, 2));
        headings.Should().NotContain(h => h.Source == "notes/glossary.md");
    }

    [Fact]
    public void TheTextAndPlace_AreThePiecesOwn()
    {
        var unit = Unit("docs/workers.md", "Workers / Heartbeats");
        unit.Text.Should().Be("A worker that misses three heartbeats is marked offline.");
        unit.Ordinal.Should().Be(2);
        unit.SectionOrdinal.Should().Be(2);
        unit.Position.Should().Be(1);
        unit.Joint.Should().BeEmpty("a section's first piece follows nothing of its section");
        unit.Lines.Should().Be(new LineRange(9, 9));
        unit.SectionLines.Should().Be(new LineRange(7, 9));
        unit.State.Should().Be(UnitState.Ok);
    }

    [Fact]
    public void KeywordSearch_RanksThePieceThatCarriesTheWord()
    {
        var hits = Open.Units.KeywordSearch("\"heartbeat\"*", 10, KeywordWeights.Default.Weights);
        hits.Count.Should().Be(1);
        hits[0].SourceId.Should().Be("docs/workers.md");
        hits[0].HeadingPath.Should().Be("Workers / Heartbeats");
        hits[0].Position.Should().Be(1);
        hits[0].Lines.Should().Be(new LineRange(9, 9));
        hits[0].SignalTime.Should().NotBeEmpty("a file's modification time is its date");
        Open.Units.Texts(new[] { hits[0].Id }).Should().Equal(new Dictionary<string, string>
        {
            [hits[0].Id] = "A worker that misses three heartbeats is marked offline."
        });
        Open.Units.Texts(Array.Empty<string>()).Should().BeEmpty();
    }

    /// <summary>A removed section leaves the live lists and the full-text index, and a revived one is back in both.</summary>
    [Fact]
    public void MarkRemovedAndRevive_MoveTheSectionOutOfAnswersAndBack()
    {
        var unit = Unit("docs/workers.md", "Workers / Heartbeats");

        Open.Units.MarkRemoved(unit.Id);

        Open.Units.CountLive().Should().Be(9);
        Open.Units.RemovedInSource("docs/workers.md").Single().Id.Should().Be(unit.Id);
        Open.Units.KeywordSearch("\"heartbeat\"*", 10, KeywordWeights.Default.Weights).Should().BeEmpty("a removed section is no answer");

        Open.Units.Revive(unit.Id, unit.HeadingPath, unit.PathHash, unit.BodyHash, unit.Text, unit.Place, unit.EmbedKey);

        Open.Units.CountLive().Should().Be(10);
        Open.Units.KeywordSearch("\"heartbeat\"*", 10, KeywordWeights.Default.Weights).Single().Id.Should().Be(unit.Id, "the same unit comes back");
    }
}

public class MetaRepositoryTests : RepositoryTestBase
{
    [Fact]
    public void LoadCorpus_RecordsWhatWasOpened()
    {
        Open.Meta.CorpusPath.Should().Be(Corpus.Root.Replace('\\', '/'));
        Open.Meta.Connector.Should().Be("filesystem");
        Open.Meta.LastVerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
        Open.Meta.CorpusId.Should().Be(Open.CorpusId);
    }
}
