using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// The sync contract: a source whose version signal has not moved is never read, only changed units
// are re-ingested, a renamed heading is a section removed and one added, a removed section's row goes
// with it, and a change of line endings alone changes no section.
public sealed class IngestionPipelineTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static SyncReport ReportAfter(TestTools service) => service.LastSyncReport!;

    private static List<UnitRow> Pieces(TestTools service, string sourceId) => service.Corpus.Units.InSource(sourceId);

    [Fact]
    public async Task InitialLoad_CountsEverySourceAndUnit()
    {
        using var service = await _corpus.LoadedAsync();
        var r = ReportAfter(service);
        r.SourcesChecked.Should().Be(4);
        r.SourcesAdded.Should().Be(4);
        r.SourcesChanged.Should().Be(0);
        r.UnitsAdded.Should().Be(10, "4 in scheduler.md + 3 in workers.md + 2 in history.md + 1 fallback unit in glossary.md");
        r.UnitsSkipped.Should().Be(0);
        r.VerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
    }

    [Fact]
    public async Task NoChange_SkipsEveryUnit()
    {
        using var service = await _corpus.LoadedAsync();
        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.SourcesChanged.Should().Be(0);
        r.UnitsSkipped.Should().Be(10);
        r.UnitsAdded.Should().Be(0);
        r.UnitsChanged.Should().Be(0);
    }

    [Fact]
    public async Task EditingOneSection_ReprocessesOnlyThatUnit()
    {
        using var service = await _corpus.LoadedAsync();
        var retries = Pieces(service, "docs/scheduler.md").Single(u => u.HeadingPath == "Job Scheduler / Retries");
        var text = _corpus.ReadSource("docs/scheduler.md");
        _corpus.WriteSource("docs/scheduler.md", text.Replace("at most three times", "at most five times"));

        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.SourcesChanged.Should().Be(1);
        r.UnitsChanged.Should().Be(1, "only the Retries section changed");
        r.UnitsSkipped.Should().Be(9, "the other 3 units of scheduler.md and the 6 units of the other files");
        r.UnitsAdded.Should().Be(0);
        r.UnitsRemoved.Should().Be(0);

        // The section is the same unit, holding the edited text.
        var changed = Pieces(service, "docs/scheduler.md").Single(u => u.HeadingPath == "Job Scheduler / Retries");
        changed.Id.Should().Be(retries.Id);
        changed.Text.Should().Be("A failed step is retried at most five times.");
    }

    [Fact]
    public async Task SameLengthEdit_IsDetected()
    {
        using var service = await _corpus.LoadedAsync();
        var text = _corpus.ReadSource("docs/workers.md");
        _corpus.WriteSource("docs/workers.md", text.Replace("three heartbeats", "seven heartbeats"));
        await service.MapAsync(CancellationToken.None);
        ReportAfter(service).UnitsChanged.Should().Be(1);
    }

    /// <summary>
    /// CRLF and trailing blank lines normalize away, so no section changes. The bytes did change, and
    /// a source is unchanged only when its bytes are, so it is read into the index again and every one
    /// of its sections is found as it was.
    /// </summary>
    [Fact]
    public async Task LineEndingChange_ChangesNoSection()
    {
        using var service = await _corpus.LoadedAsync();
        var text = _corpus.ReadSource("docs/workers.md").Replace("\r\n", "\n");
        _corpus.WriteSource("docs/workers.md", text.Replace("\n", "\r\n") + "\r\n\r\n");
        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.SourcesChanged.Should().Be(1, "its bytes changed");
        r.UnitsChanged.Should().Be(0, "CRLF and trailing blank lines normalize away");
        r.UnitsAdded.Should().Be(0);
        r.UnitsRemoved.Should().Be(0);
        r.UnitsSkipped.Should().Be(10);
    }

    /// <summary>
    /// A section is known by its address: a renamed heading is a section removed and one added,
    /// whatever its body, exactly as in an index built from the document as it reads.
    /// </summary>
    [Fact]
    public async Task RenamingAHeading_IsASectionRemovedAndOneAdded()
    {
        using var service = await _corpus.LoadedAsync();
        var text = _corpus.ReadSource("docs/scheduler.md");
        _corpus.WriteSource("docs/scheduler.md", text.Replace("## Retries", "## Retry limits"));

        var meta = TestCorpus.Meta(await service.MapAsync(CancellationToken.None));
        var r = ReportAfter(service);
        r.UnitsChanged.Should().Be(0);
        r.UnitsAdded.Should().Be(1);
        r.UnitsRemoved.Should().Be(1);

        Pieces(service, "docs/scheduler.md").Select(u => u.HeadingPath).Should().Equal(
            "Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retry limits");
        meta["reasons"]!.Should().BeEmpty("a renamed heading is an ordinary edit");
    }

    [Fact]
    public async Task RemovingAFile_RemovesItsSections()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.DeleteSource("docs/workers.md");

        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.SourcesRemoved.Should().Be(1);
        r.UnitsRemoved.Should().Be(3);

        Pieces(service, "docs/workers.md").Should().BeEmpty();
        service.Corpus.Sources.Find("docs/workers.md").Should().BeNull();
        service.Store.Scalar<int>("SELECT (SELECT count(*) FROM units) + (SELECT count(*) FROM units_fts)").Should().Be(14, "seven sections are left in each table");
        TestCorpus.Data(await service.SearchAsync("heartbeats", null, null, CancellationToken.None))["passages"]!
            .Should().BeEmpty("a removed section is in no answer");
        service.Corpus.Units.Count(Scope.Corpus).Should().Be(7);
    }

    /// <summary>A file that comes back with the size and time it had is read as a new one, though its signal is the one it was deleted with.</summary>
    [Fact]
    public async Task RestoringAFile_AddsItsUnitsAgain()
    {
        using var service = await _corpus.LoadedAsync();
        var signal = service.Corpus.Sources.Find("docs/workers.md")!.Version;
        var original = _corpus.ReadSource("docs/workers.md");
        _corpus.DeleteSource("docs/workers.md");
        await service.MapAsync(CancellationToken.None);
        _corpus.WriteSource("docs/workers.md", original);
        File.SetLastWriteTimeUtc(_corpus.SourcePath("docs/workers.md"), TestCorpus.FixedNow.UtcDateTime);

        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.SourcesAdded.Should().Be(1, "a returning source is a new one");
        r.UnitsAdded.Should().Be(3);
        service.Corpus.Sources.Find("docs/workers.md")!.Version.Should().Be(signal);
        TestCorpus.Data(await service.SearchAsync("heartbeats", null, null, CancellationToken.None))["passages"]!
            .Single()["key"]!.Value<string>().Should().Be("docs/workers.md#Workers / Heartbeats@1");
    }

    [Fact]
    public async Task RemovingOneSection_RemovesOnlyItsUnit()
    {
        using var service = await _corpus.LoadedAsync();
        var text = _corpus.ReadSource("docs/workers.md");
        var cut = text[..text.IndexOf("## Heartbeats", StringComparison.Ordinal)];
        _corpus.WriteSource("docs/workers.md", cut);

        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.UnitsRemoved.Should().Be(1);
        r.UnitsSkipped.Should().Be(9);
        Pieces(service, "docs/workers.md").Select(u => u.HeadingPath).Should().Equal("Workers", "Workers / Capacity");
    }

    [Fact]
    public async Task NewFile_AddsUnitsWithoutTouchingOthers()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.WriteSource("docs/queues.md", "# Queues\n\n## Depth\n\nA queue holds at most one thousand jobs.\n");
        await service.MapAsync(CancellationToken.None);
        var r = ReportAfter(service);
        r.SourcesAdded.Should().Be(1);
        r.UnitsAdded.Should().Be(2, "the empty 'Queues' unit and the 'Queues / Depth' unit");
        r.UnitsSkipped.Should().Be(10);
    }

    [Fact]
    public async Task ManyEditsBetweenQueries_CostOneSync()
    {
        using var service = await _corpus.LoadedAsync();
        var a = _corpus.ReadSource("docs/workers.md");
        _corpus.WriteSource("docs/workers.md", a.Replace("one job", "two jobs"));
        _corpus.WriteSource("docs/workers.md", a.Replace("one job", "three jobs"));
        _corpus.WriteSource("docs/workers.md", a); // net difference: none
        await service.MapAsync(CancellationToken.None);
        ReportAfter(service).SourcesChanged.Should().Be(0, "only the net difference is synchronized");
    }

    [Fact]
    public async Task UnitIdsSurviveEveryEditThatKeepsTheirSection()
    {
        using var service = await _corpus.LoadedAsync();
        var before = Pieces(service, "docs/scheduler.md").ToDictionary(u => u.HeadingPath, u => u.Id);
        var text = _corpus.ReadSource("docs/scheduler.md");
        _corpus.WriteSource("docs/scheduler.md", text.Replace("strictly by priority", "by priority")
            .Replace("## Retries", "## Queue depth\n\nQueues are bounded.\n\n## Retries", StringComparison.Ordinal));
        await service.MapAsync(CancellationToken.None);
        var after = Pieces(service, "docs/scheduler.md").ToDictionary(u => u.HeadingPath, u => u.Id);
        after.Where(kv => before.ContainsKey(kv.Key)).Should().BeEquivalentTo(before,
            "a section's body changing, and a section added before another, leave every unit where its address is");
        after.Keys.Should().Contain("Job Scheduler / Queue depth");
    }

    // ---- the signal: what a verification actually reads --------------------

    /// <summary>
    /// What this pipeline exists for. A second answer over an unchanged corpus
    /// does not open, normalize and hash every file to produce the version it
    /// compares; the modification time and the size answer that, and nothing
    /// is read at all.
    /// </summary>
    [Fact]
    public async Task UnchangedCorpus_FetchesNothing()
    {
        var connector = new FakeConnector(_corpus.Root);
        using var service = _corpus.NewTools(_ => connector);
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
        connector.Fetches.Should().Be(4, "the first load reads every source once");

        connector.Fetched.Clear();
        await service.MapAsync(CancellationToken.None);

        connector.Fetched.Should().BeEmpty("no signal moved, so no document was read");
        var r = ReportAfter(service);
        r.SourcesChecked.Should().Be(4);
        r.SourcesSkipped.Should().Be(4);
        r.SourcesReadUnchanged.Should().Be(0);
        r.SourcesChanged.Should().Be(0);
        r.UnitsSkipped.Should().Be(10, "every unit of every skipped source is still accounted for");
    }

    /// <summary>
    /// A file somebody saved without changing a character: the signal moved, so
    /// it is read, and the hash then says there is nothing to do. One read, no
    /// unit work — which is the whole difference between a touch and an edit.
    /// </summary>
    [Fact]
    public async Task TouchedFile_IsFetchedButNotReingested()
    {
        var connector = new FakeConnector(_corpus.Root);
        using var service = _corpus.NewTools(_ => connector);
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        connector.Fetched.Clear();
        _corpus.WriteSource("docs/workers.md", _corpus.ReadSource("docs/workers.md"));
        await service.MapAsync(CancellationToken.None);

        connector.Fetched.Should().Equal(new[] { "docs/workers.md" }, "only the file whose signal moved is read");
        var r = ReportAfter(service);
        r.SourcesReadUnchanged.Should().Be(1);
        r.SourcesSkipped.Should().Be(3);
        r.SourcesChanged.Should().Be(0, "the text is identical, so nothing was re-ingested");
        r.UnitsChanged.Should().Be(0);
        r.UnitsSkipped.Should().Be(10);
    }

    /// <summary>
    /// The race the re-check under the transaction exists for: the listing says a source moved, and by
    /// the time the lock is held another server has applied that very version. The read cost was
    /// paid but nothing was read into the corpus, so the report counts it read unchanged, not fetched.
    /// </summary>
    [Fact]
    public async Task ASignalThatMovedBeforeTheLock_IsReadUnchanged_AndIsNotCountedAsAFetch()
    {
        var connector = new FakeConnector(_corpus.Root);
        using var service = _corpus.NewTools(_ => connector);
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        connector.SignalMovedBeforeTheLock = "docs/workers.md";
        connector.Fetched.Clear();
        await service.MapAsync(CancellationToken.None);

        connector.Fetched.Should().Equal(new[] { "docs/workers.md" }, "the diff had to read it to find out");
        var r = ReportAfter(service);
        r.SourcesChecked.Should().Be(4);
        r.SourcesSkipped.Should().Be(3, "the other three never moved at all");
        r.SourcesReadUnchanged.Should().Be(1, "the locked re-check found the version already applied");
        r.SourcesFetched.Should().Be(0, "nothing was read into the corpus");
        r.SourcesAdded.Should().Be(0);
        r.SourcesChanged.Should().Be(0);
        r.UnitsChanged.Should().Be(0);
        r.UnitsSkipped.Should().Be(10, "its three units are accounted for like any unchanged source's");
    }

    [Fact]
    public async Task EditedSection_IsTheOnlyUnitReingested()
    {
        var connector = new FakeConnector(_corpus.Root);
        using var service = _corpus.NewTools(_ => connector);
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        connector.Fetched.Clear();
        var text = _corpus.ReadSource("docs/scheduler.md");
        _corpus.WriteSource("docs/scheduler.md", text.Replace("at most three times", "at most five times"));
        await service.MapAsync(CancellationToken.None);

        connector.Fetched.Should().Equal("docs/scheduler.md");
        var r = ReportAfter(service);
        r.SourcesChanged.Should().Be(1);
        r.SourcesSkipped.Should().Be(3);
        r.SourcesReadUnchanged.Should().Be(0);
        r.UnitsChanged.Should().Be(1, "only the Retries section changed");
        r.UnitsSkipped.Should().Be(9);
    }

    /// <summary>
    /// Nothing is skipped in silence: a file an include glob matches whose type has no format is a
    /// source with a warning and no sections, and every answer says so until a format exists or the
    /// glob is narrowed.
    /// </summary>
    [Fact]
    public async Task UnsupportedContentType_IsAStatedWarning()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.WriteSource("docs/diagram.svg", "<svg><text>not a document doclens reads</text></svg>");

        using var tools = _corpus.NewTools(path => new FileSystemConnector(path,
            TestConnectors.Settings(include: new[] { "**/*.md", "**/*.svg" })));
        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        var map = TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        var document = map["documents"]!.Single(d => d["source"]!.Value<string>() == "docs/diagram.svg");
        document["warnings"]!.Values<string>().Should().Equal(
            "docs/diagram.svg: unsupported content type application/octet-stream (no format registered)");
        document["headings"]!.Should().BeEmpty("nothing could be read out of it");
        map["totals"]!["sourcesWithWarnings"]!.Value<int>().Should().Be(1);

        var meta = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None));
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Contain(
            "corpus-wide: 1 source has an unsupported content type and holds no sections: docs/diagram.svg");
    }

    /// <summary>
    /// A plain-text and an HTML file on disk are documents, and the section they produce is
    /// addressable like any other.
    /// </summary>
    [Fact]
    public async Task TextAndHtmlFilesOnDisk_AreIngested()
    {
        _corpus.WriteSource("notes/release.txt", "Release notes\n\nStaging is frozen on Fridays.\n");
        _corpus.WriteSource("notes/page.html", "<h1>Page</h1><p>Badges expire yearly.</p>");
        using var service = await _corpus.LoadedAsync();

        var map = TestCorpus.Data(await service.MapAsync(CancellationToken.None));
        map["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "docs/workers.md",
            "notes/glossary.md", "notes/page.html", "notes/release.txt");
        map["documents"]!.Single(d => d["source"]!.Value<string>() == "notes/page.html")["title"]!
            .Value<string>().Should().Be("Page");
        map["documents"]!.Single(d => d["source"]!.Value<string>() == "notes/release.txt")["title"]!
            .Value<string>().Should().Be("Release notes");

        var page = TestCorpus.Data(await service.GetAsync("notes/page.html#Page", null, CancellationToken.None));
        page["text"]!.Value<string>().Should().Be("Badges expire yearly.");
    }

    // ---- what a format could not read, and where a unit sits ---------------

    /// <summary>
    /// A format that could not read all of a document says so, stored against the source and counted
    /// under its own reason, so an answer over that corpus is best_effort until the file is fixed. The
    /// sentence is pinned because it is what a reader acts on.
    /// </summary>
    [Fact]
    public async Task AFormatWarning_IsStoredOnTheSource_AndCounted()
    {
        _corpus.WriteSource("notes/page.html", "<h1>Page</h1><p>Kept.</p><!-- and then nothing");
        using var service = await _corpus.LoadedAsync();

        var map = TestCorpus.Data(await service.MapAsync(CancellationToken.None));
        var document = map["documents"]!.Single(d => d["source"]!.Value<string>() == "notes/page.html");
        document["warnings"]!.Values<string>().Should().Equal(
            "unterminated comment at offset 25; the rest of the document was ignored");
        map["totals"]!["sourcesWithWarnings"]!.Value<int>().Should().Be(1);

        TestCorpus.Meta(await service.MapAsync(CancellationToken.None))["reasons"]!.Values<string>()
            .Should().Equal("corpus-wide: 1 source has format warnings (part of its text could not be decoded or parsed as written): notes/page.html");
    }

    /// <summary>
    /// A unit's ordinal is its section's place in the document, zero-based and
    /// in document order. Every answer that lists a document's units is ordered
    /// by it, so a reconciler that wrote a constant would silently reorder every
    /// document in the corpus.
    /// </summary>
    [Fact]
    public async Task UnitOrdinals_AreZeroBasedAndInDocumentOrder()
    {
        using var service = await _corpus.LoadedAsync();

        var scheduler = service.Store.Query(
            "SELECT heading_path, ordinal FROM units WHERE source_id = 'docs/scheduler.md' ORDER BY char_start",
            r => (Heading: r.GetString(0), Ordinal: (int)r.GetInt64(1)));
        // Ordered by where they sit in the file, the ordinals count up from zero.
        scheduler.Select(u => u.Ordinal).Should().Equal(0, 1, 2, 3);
        scheduler.Select(u => u.Heading).Should().Equal(
            "Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retries");

        // Every source, not just that one: ordinals are 0..n-1 with no gaps.
        foreach (var source in new[] { "docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md" })
        {
            var ordinals = service.Store.Query(
                "SELECT ordinal FROM units WHERE source_id = $s ORDER BY char_start",
                r => (int)r.GetInt64(0), ("$s", source));
            ordinals.Should().BeEquivalentTo(Enumerable.Range(0, ordinals.Count), o => o.WithStrictOrdering(),
                $"{source} has 0..n-1 in document order");
        }

        // And an edit keeps them in order: an inserted section shifts the rest.
        var text = _corpus.ReadSource("docs/workers.md");
        _corpus.WriteSource("docs/workers.md",
            text.Replace("## Capacity", "## Intake\n\nJobs arrive through the intake queue.\n\n## Capacity"));
        await service.MapAsync(CancellationToken.None);
        service.Store.Query(
            "SELECT heading_path, ordinal FROM units WHERE source_id = 'docs/workers.md' ORDER BY char_start",
            r => (Heading: r.GetString(0), Ordinal: (int)r.GetInt64(1)))
            .Select(u => (u.Heading, u.Ordinal)).Should().Equal(
                ("Workers", 0), ("Workers / Intake", 1), ("Workers / Capacity", 2), ("Workers / Heartbeats", 3));
    }

    // ---- the way past the signal's blind spot ------------------------------

    /// <summary>
    /// The known blind spot, and the way out of it. A modification time and a
    /// size are what the signal is, so an edit that keeps both is invisible to
    /// it: two edits inside one filesystem tick, a restored backup, an editor
    /// that puts the timestamp back. <c>load_corpus(force: true)</c> re-reads
    /// every source regardless of its signal; the content hash then still
    /// decides, per source, whether any unit is re-ingested.
    /// </summary>
    [Fact]
    public async Task LoadCorpusWithForce_ReReadsEverySource_WhateverTheSignalSays()
    {
        var connector = new FakeConnector(_corpus.Root);
        using var service = _corpus.NewTools(_ => connector);
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        // An edit that keeps the length and puts the modification time back.
        var path = _corpus.SourcePath("docs/workers.md");
        var before = new FileInfo(path);
        var when = before.LastWriteTimeUtc;
        var length = before.Length;
        _corpus.WriteSource("docs/workers.md",
            _corpus.ReadSource("docs/workers.md").Replace("three heartbeats", "seven heartbeats"));
        File.SetLastWriteTimeUtc(path, when);
        new FileInfo(path).Length.Should().Be(length, "the edit must keep the size, or the signal would catch it");
        new FileInfo(path).LastWriteTimeUtc.Should().Be(when, "and the modification time, for the same reason");

        // A normal sync cannot see it: nothing is read at all.
        connector.Fetched.Clear();
        await service.MapAsync(CancellationToken.None);
        connector.Fetched.Should().BeEmpty("no signal moved, so nothing was read");
        ReportAfter(service).SourcesSkipped.Should().Be(4);
        ReportAfter(service).UnitsChanged.Should().Be(0);

        // force: true reads all four, and the hash then says which one changed.
        connector.Fetched.Clear();
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None, force: true);
        connector.Fetched.Should().Equal(
            "docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");
        var forced = ReportAfter(service);
        forced.SourcesFetched.Should().Be(4, "force re-reads every listed source");
        forced.SourcesSkipped.Should().Be(0, "nothing was taken on the signal's word");
        forced.SourcesReadUnchanged.Should().Be(3, "three were read and turned out identical");
        forced.SourcesChanged.Should().Be(1);
        forced.UnitsChanged.Should().Be(1, "only the Heartbeats section differs");

        var unit = TestCorpus.Data(await service.GetAsync(
            "docs/workers.md#Workers / Heartbeats", null, CancellationToken.None));
        unit["text"]!.Value<string>().Should().Contain("seven heartbeats");
    }

    /// <summary>Without force, a load is the ordinary signal-gated sync.</summary>
    [Fact]
    public async Task LoadCorpusWithoutForce_StillSkipsWhatTheSignalSaysIsUnchanged()
    {
        var connector = new FakeConnector(_corpus.Root);
        using var service = _corpus.NewTools(_ => connector);
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        connector.Fetched.Clear();
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        connector.Fetched.Should().BeEmpty();
        ReportAfter(service).SourcesFetched.Should().Be(0);
        ReportAfter(service).SourcesSkipped.Should().Be(4);
    }
}
