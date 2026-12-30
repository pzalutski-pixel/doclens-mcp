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
        Open.Units.InSource(sourceId).Single(u => u.HeadingPath == heading);
}

public class SourceRepositoryTests : RepositoryTestBase
{
    [Fact]
    public void All_IsEveryIndexedSource_ById()
    {
        Open.Sources.All(Scope.Corpus).Select(s => s.Id).Should()
            .Equal("docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");
        Open.Sources.Count(Scope.Corpus).Should().Be(4);
    }

    [Fact]
    public void Find_ReturnsTheRowWithItsTitleAndConnector()
    {
        var source = Open.Sources.Find("docs/scheduler.md");
        source.Should().NotBeNull();
        source!.Title.Should().Be("Job Scheduler");
        source.Connector.Should().Be("filesystem");
        source.LastVerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
        Open.Sources.Find("docs/nothing.md").Should().BeNull();
    }

    /// <summary>A source's warnings are what the last read of it said, counted once per source and by whether a format reads it.</summary>
    [Fact]
    public void Warnings_AreWhatTheLastReadSaid()
    {
        Open.Sources.CountWithWarnings(Scope.Corpus).Should().Be(0);

        Open.Sources.Upsert("docs/workers.md", "filesystem", null, "Workers", "mtime:1;size:1", "", "hash", "text/markdown", "{}", null, null, 9,
            """["first problem","second problem"]""", "2026-09-19T00:00:00.000Z");

        Open.Sources.CountWithWarnings(Scope.Corpus).Should().Be(1);
        Open.Sources.IdsWithFormatWarnings(new[] { "text/markdown" }).Should().Equal("docs/workers.md");
        Open.Sources.IdsWithFormatWarnings(new[] { "text/plain" }).Should().BeEmpty("a source of a type no format reads has a reason of its own");
        Open.Sources.Find("docs/workers.md")!.Warnings.Should().Be("""["first problem","second problem"]""");
    }

    [Fact]
    public void Delete_TakesASourceWithoutPiecesOutOfTheIndex_AndRefusesOneThatHasThem()
    {
        var early = () => Open.Sources.Delete("docs/history.md");
        early.Should().Throw<Microsoft.Data.Sqlite.SqliteException>("a piece never outlives its document's row");

        Open.Units.DeleteInSource("docs/history.md").Should().Be(2);
        Open.Sources.Delete("docs/history.md");

        Open.Sources.Find("docs/history.md").Should().BeNull();
        Open.Sources.Count(Scope.Corpus).Should().Be(3);
        Open.Units.Count(Scope.Corpus).Should().Be(8);
    }

    [Fact]
    public void TouchVerified_MovesOnlyTheVerificationStamp()
    {
        Open.Sources.TouchVerified("notes/glossary.md", "2026-09-20T08:00:00.000Z");
        Open.Sources.Find("notes/glossary.md")!.LastVerifiedAt.Should().Be("2026-09-20T08:00:00.000Z");
        Open.Sources.Find("docs/workers.md")!.LastVerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
    }
}

public class UnitRepositoryTests : RepositoryTestBase
{
    [Fact]
    public void InSource_IsTheDocumentInReadingOrder()
    {
        Open.Units.InSource("docs/scheduler.md").Select(u => u.HeadingPath).Should()
            .Equal("Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retries");
        Open.Units.InSource("notes/glossary.md").Single().HeadingPath.Should().BeEmpty();
    }

    [Fact]
    public void Counts_AreTheWholeCorpus()
    {
        Open.Units.Count(Scope.Corpus).Should().Be(10);
        Open.Units.InSource("docs/workers.md").Count.Should().Be(3);
        Open.Units.CountsBySource(Scope.Corpus)["docs/workers.md"].Should().Be(3);
    }

    /// <summary>Each section with a heading once, with the lines it occupies from its heading on and how many pieces it holds.</summary>
    [Fact]
    public void Headings_AreTheHeadedSections_WithTheirLinesAndPieces()
    {
        var headings = Open.Units.Headings(Scope.Corpus);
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
    }

    [Fact]
    public void KeywordSearch_RanksThePieceThatCarriesTheWord()
    {
        var hits = Open.Units.KeywordSearch("\"heartbeat\"*", Scope.Corpus, 10, KeywordWeights.Default.Weights);
        hits.Count.Should().Be(1);
        hits[0].SourceId.Should().Be("docs/workers.md");
        hits[0].HeadingPath.Should().Be("Workers / Heartbeats");
        hits[0].Position.Should().Be(1);
        hits[0].Lines.Should().Be(new LineRange(9, 9));
        Open.Units.Texts(new[] { hits[0].Id }).Should().Equal(new Dictionary<long, string>
        {
            [hits[0].Id] = "A worker that misses three heartbeats is marked offline."
        });
        Open.Units.Texts(Array.Empty<long>()).Should().BeEmpty();
    }

    /// <summary>A deleted piece is in no list and no search, and its id is never another's.</summary>
    [Fact]
    public void Delete_TakesThePieceOutOfEveryAnswer_AndItsIdIsNotGivenAgain()
    {
        var last = Open.Units.InSource("notes/glossary.md").Single();
        Tools.Store.Scalar<long>("SELECT max(id) FROM units").Should().Be(last.Id, "the last document's piece has the highest id");

        Open.Units.Delete(last.Id);

        Open.Units.Count(Scope.Corpus).Should().Be(9);
        Open.Units.Texts(new[] { last.Id }).Should().BeEmpty();
        Open.Units.Hits(new[] { last.Id }, Scope.Corpus).Should().BeEmpty();
        Tools.Store.Scalar<int>("SELECT count(*) FROM units_fts").Should().Be(9);
        Open.Units.Insert(last.SourceId, last.HeadingPath, last.BodyHash, last.Text, last.Place, last.EmbedKey);
        Open.Units.InSource("notes/glossary.md").Single().Id.Should().BeGreaterThan(last.Id, "an id read before the delete names no other piece after it");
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
