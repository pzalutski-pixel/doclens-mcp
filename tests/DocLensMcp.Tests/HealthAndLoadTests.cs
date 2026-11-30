using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// load_corpus opens (or creates) the index for a directory and verifies it
// once; health_check reports what is loaded without verifying anything. The
// index is a file in the data directory — never inside the corpus.
public sealed class HealthAndLoadTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static async Task<JToken> Health(TestTools service) =>
        TestCorpus.Data(await service.GetHealthCheckAsync(CancellationToken.None));

    private static void AssertFixtureCounts(JToken counts)
    {
        counts["sources"]!.Value<int>().Should().Be(4);
        counts["units"]!.Value<int>().Should().Be(10);
        counts["sourcesWithWarnings"]!.Value<int>().Should().Be(0);
    }

    // ---- health_check -----------------------------------------------------

    [Fact]
    public async Task HealthBeforeLoad_SaysSoAndAsksForACorpus()
    {
        using var service = _corpus.NewTools();
        var envelope = await service.GetHealthCheckAsync(CancellationToken.None);
        var data = TestCorpus.Data(envelope);

        data["corpus"]!["loaded"]!.Value<bool>().Should().BeFalse();
        data["corpus"]!["lastSync"].Should().BeNull("no corpus, no verification to cost anything");
        data["server"]!["name"]!.Value<string>().Should().Be("doclens");
        data["server"]!["formats"]!.Values<string>().Should().Equal(
            new[] { "text/markdown", "text/plain", "text/html" },
            "the formats this build has are the server's, whether or not a corpus is open");
        data["sync"]!["mode"]!.Value<string>().Should().Be("strict");
        data["sync"]!["lastVerifiedAt"]!.Type.Should().Be(JTokenType.Null);
        data["sync"]!["lastReport"]!.Type.Should().Be(JTokenType.Null);
        data["schemaVersion"]!.Value<int>().Should().Be(26);
        data["timeoutSeconds"]!.Value<int>().Should().Be(30);
        data["loadTimeoutSeconds"]!.Value<int>().Should().Be(600, "a load has its own bound");
        data["maxResults"]!.Value<int>().Should().Be(50);
        data["absolutePaths"]!.Value<bool>().Should().BeFalse();

        var meta = TestCorpus.Meta(envelope);
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Equal("no corpus is loaded");
        TestCorpus.ToJObject(envelope)["suggestedNextTools"]!.Values<string>().Should().Equal("load_corpus");
    }

    [Fact]
    public async Task HealthAfterLoadAndACall_ReportsTheIndexAndItsCounts()
    {
        using var service = await _corpus.LoadedAsync();
        TestCorpus.Data(await service.MapAsync(CancellationToken.None));
        var envelope = await service.GetHealthCheckAsync(CancellationToken.None);
        var data = TestCorpus.Data(envelope);
        var corpus = data["corpus"]!;

        corpus["loaded"]!.Value<bool>().Should().BeTrue();
        corpus["corpusId"]!.Value<string>().Should().MatchRegex("^corpus-[0-9a-f]{8}$");
        corpus["corpusPath"]!.Value<string>().Should().Be(_corpus.Root.Replace('\\', '/'));
        corpus["indexFile"]!.Value<string>().Should().EndWith(
            $".build-{DataDirectory.BuildTag(BuildIdentity.Current)}.cut-{ContentHash.Of(PieceSizing.Approximate.Cut)[..12]}.db",
            "an index is named for the build that made it and the way its pieces are cut");
        corpus["connector"]!.Value<string>().Should().Be("filesystem");
        AssertFixtureCounts(corpus["counts"]!);

        // What the last verification cost, in sources. health_check does not
        // verify, so this is the figure of the map call before it: four
        // signals unmoved, so four sources were never opened and nothing was
        // read, added, changed or removed. That is what the signal buys.
        var cost = corpus["lastSync"]!;
        cost["fetched"]!.Value<int>().Should().Be(0, "no signal moved, so nothing was read");
        cost["skipped"]!.Value<int>().Should().Be(4, "all four were skipped on their signal");
        cost["readUnchanged"]!.Value<int>().Should().Be(0, "nothing was read, so nothing was read in vain");
        cost["added"]!.Value<int>().Should().Be(0);
        cost["changed"]!.Value<int>().Should().Be(0);
        cost["removed"]!.Value<int>().Should().Be(0);

        data["server"]!["formats"]!.Values<string>().Should().Equal(
            new[] { "text/markdown", "text/plain", "text/html" });
        data["sync"]!["lastVerifiedAt"]!.Value<string>().Should().Be("2026-09-18T12:00:00.000Z");
        data["sync"]!["lastReport"]!["sourcesChecked"]!.Value<int>().Should().Be(4);

        // health_check does not verify, and says so rather than calling its answer complete.
        TestCorpus.Meta(envelope)["reasons"]!.Values<string>().Should().Equal(
            "the corpus was not verified against its sources during this query");
    }

    /// <summary>
    /// Straight after a first load, with no call between to verify again, the cost block is the load's
    /// own: four sources read and added, none skipped. health_check never synchronizes, so it always
    /// reports the last other call's figure.
    /// </summary>
    [Fact]
    public async Task HealthAfterAFirstLoad_ReportsWhatThatLoadRead()
    {
        using var service = _corpus.NewTools();
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        var cost = (await Health(service))["corpus"]!["lastSync"]!;

        cost["fetched"]!.Value<int>().Should().Be(4, "a first load has no signals to compare and reads all four");
        cost["skipped"]!.Value<int>().Should().Be(0, "nothing could be skipped: nothing had been seen before");
        cost["readUnchanged"]!.Value<int>().Should().Be(0, "every one of the four was new");
        cost["added"]!.Value<int>().Should().Be(4);
        cost["changed"]!.Value<int>().Should().Be(0);
        cost["removed"]!.Value<int>().Should().Be(0);
    }

    // ---- load_corpus ------------------------------------------------------

    [Fact]
    public async Task Load_IndexesEverySourceAndReportsWhatItDid()
    {
        using var service = _corpus.NewTools();
        var envelope = await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
        var data = TestCorpus.Data(envelope);

        data["corpusId"]!.Value<string>().Should().MatchRegex("^corpus-[0-9a-f]{8}$");
        data["corpusPath"]!.Value<string>().Should().Be(_corpus.Root.Replace('\\', '/'));
        data["indexFile"]!.Value<string>().Should().Be(
            DataDirectory.IndexFile(_corpus.DataDir, data["corpusId"]!.Value<string>()!, BuildIdentity.Current, PieceSizing.Approximate.Cut)
                .Replace('\\', '/'));
        data["indexFile"]!.Value<string>().Should().EndWith(
            $"/corpora/{data["corpusId"]!.Value<string>()}/index.build-{DataDirectory.BuildTag(BuildIdentity.Current)}.cut-"
            + $"{ContentHash.Of(PieceSizing.Approximate.Cut)[..12]}.db");
        data["connector"]!.Value<string>().Should().Be("filesystem");

        data["sync"]!["sourcesAdded"]!.Value<int>().Should().Be(4);
        data["sync"]!["unitsAdded"]!.Value<int>().Should().Be(10);
        data["sync"]!["verifiedAt"]!.Value<string>().Should().Be("2026-09-18T12:00:00.000Z");
        AssertFixtureCounts(data["counts"]!);

        TestCorpus.ToJObject(envelope)["suggestedNextTools"]!.Values<string>().Should().Equal("map", "health_check");
    }

    [Fact]
    public async Task ExplicitCorpusId_NamesTheIndexFileInTheDataDirectory()
    {
        using var service = _corpus.NewTools();
        var data = TestCorpus.Data(await service.LoadCorpusAsync(_corpus.Root, "my-index", CancellationToken.None));

        data["corpusId"]!.Value<string>().Should().Be("my-index");
        var name = DataDirectory.IndexFileName(BuildIdentity.Current, PieceSizing.Approximate.Cut);
        data["indexFile"]!.Value<string>().Should().EndWith($"/corpora/my-index/{name}");
        File.Exists(Path.Combine(DataDirectory.CorpusFolder(_corpus.DataDir, "my-index"), name)).Should()
            .BeTrue("the index is a real file in the corpus's folder of the data directory");
        data["indexFile"]!.Value<string>().Should().NotStartWith(_corpus.Root.Replace('\\', '/'),
            "the index never lives inside the corpus it indexes");
    }

    [Fact]
    public async Task WhitespaceCorpusId_FallsBackToTheDerivedId()
    {
        using var service = _corpus.NewTools();
        // A blank id is "absent": the id is derived from the directory instead.
        TestCorpus.Data(await service.LoadCorpusAsync(_corpus.Root, "   ", CancellationToken.None))
            ["corpusId"]!.Value<string>().Should().Be(DataDirectory.CorpusIdFor(_corpus.Root))
            .And.Subject.Should().MatchRegex("^corpus-[0-9a-f]{8}$");
    }

    [Fact]
    public async Task ALoad_StoresEverySectionAsOk()
    {
        using var service = await _corpus.LoadedAsync();
        service.Store.Scalar<int>("SELECT count(*) FROM units WHERE state != 'ok'").Should().Be(0);
        service.Store.Scalar<int>("SELECT count(*) FROM units").Should().Be(10);
    }

    [Fact]
    public async Task TheIndexFileIsTheState_ASecondServiceReadsNothingAgain()
    {
        var first = await _corpus.LoadedAsync();
        var countsBefore = TestCorpus.ToJObject(await first.GetHealthCheckAsync(CancellationToken.None))
            ["data"]!["corpus"]!["counts"]!.ToString();
        first.Dispose();

        using var second = _corpus.NewTools();
        var load = TestCorpus.Data(await second.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        load["sync"]!["sourcesSkipped"]!.Value<int>().Should().Be(4, "the sections the first service read are in the SQLite file");
        load["sync"]!["sourcesFetched"]!.Value<int>().Should().Be(0);
        var counts = (await Health(second))["corpus"]!["counts"]!;
        AssertFixtureCounts(counts);
        counts.ToString().Should().Be(countsBefore);
    }

    [Fact]
    public async Task LoadingASecondCorpus_ReplacesTheFirst()
    {
        using var service = await _corpus.LoadedAsync();
        // A separate directory under the same temp base, so disposal cleans it up too.
        var other = Path.Combine(Directory.GetParent(_corpus.Root)!.FullName, "other-corpus");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "readme.md"), "# Other\n\nOne section only.\n");

        var data = TestCorpus.Data(await service.LoadCorpusAsync(other, null, CancellationToken.None));
        data["corpusPath"]!.Value<string>().Should().Be(Path.GetFullPath(other).Replace('\\', '/'));

        var corpus = (await Health(service))["corpus"]!;
        corpus["corpusPath"]!.Value<string>().Should().Be(Path.GetFullPath(other).Replace('\\', '/'));
        corpus["counts"]!["sources"]!.Value<int>().Should().Be(1);
        corpus["counts"]!["units"]!.Value<int>().Should().Be(1, "the second corpus has its own index");
    }

    // ---- errors -----------------------------------------------------------

    [Fact]
    public async Task MissingDirectory_IsCorpusPathNotFound()
    {
        using var service = _corpus.NewTools();
        var missing = Path.Combine(_corpus.Root, "no-such-directory");
        var error = TestCorpus.ErrorOf(await service.LoadCorpusAsync(missing, null, CancellationToken.None), ErrorCodes.CorpusPathNotFound);
        error["message"]!.Value<string>().Should().Be($"Corpus directory not found: {Path.GetFullPath(missing)}");
        error["hint"]!.Value<string>().Should().Be(Composition.Connectors().WhatACorpusPathMayBe);
    }

    [Fact]
    public async Task EmptyCorpusPath_IsAnInvalidParameterError()
    {
        using var service = _corpus.NewTools();
        TestCorpus.ErrorOf(await service.LoadCorpusAsync("   ", null, CancellationToken.None), ErrorCodes.InvalidParameter)
            ["message"]!.Value<string>().Should().Be("corpusPath must not be empty");
        service.IsLoaded.Should().BeFalse("a refused load leaves the service unloaded");
    }
    /// <summary>
    /// A failed load keeps the corpus already open and leaves nothing unverified open. A path no
    /// connector can read is refused before anything is opened, and a load whose sources cannot be
    /// verified reports VERIFICATION_FAILED and closes what it opened. The open corpus is switched only
    /// after verification, so either way health_check still reports the first corpus, its connector open.
    /// </summary>
    [Fact]
    public async Task ALoadThatFails_LeavesThePreviousCorpusOpen()
    {
        var other = Path.Combine(Directory.GetParent(_corpus.Root)!.FullName, "unverifiable-corpus");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "readme.md"), "# Other\n\nOne section only.\n");
        var first = new DisposeCountingConnector(_corpus.Root);
        var second = new DisposeCountingConnector(other) { ListFailure = () => new IOException("the sources moved") };

        using var service = new TestTools(_corpus.Config, () => TestCorpus.FixedNow,
            path => path.Replace('\\', '/').EndsWith("unverifiable-corpus", StringComparison.Ordinal) ? second : first);
        TestCorpus.Data(await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        // A path the connector cannot be built for is refused before the open corpus is touched.
        var missing = Path.Combine(_corpus.Root, "no-such-directory");
        TestCorpus.ErrorOf(await service.LoadCorpusAsync(missing, null, CancellationToken.None), ErrorCodes.CorpusPathNotFound);
        first.Disposed.Should().Be(0, "a refused load closes nothing");
        var still = (await Health(service))["corpus"]!;
        still["loaded"]!.Value<bool>().Should().BeTrue();
        still["corpusPath"]!.Value<string>().Should().Be(Path.GetFullPath(_corpus.Root).Replace('\\', '/'));
        still["counts"]!["sources"]!.Value<int>().Should().Be(4, "the corpus the first load opened is still the open one");
        still["counts"]!["units"]!.Value<int>().Should().Be(10);

        // A load that opens its index and then cannot verify its sources says so.
        var act = () => service.LoadCorpusAsync(other, null, CancellationToken.None);
        (await act.Should().ThrowAsync<VerificationFailedException>()).WithMessage("the sources moved");

        // Nothing is switched until the new corpus is whole: the one that failed is closed, and the one
        // that was open still is.
        second.Disposed.Should().Be(1, "the corpus that failed to load is closed, so no connector is leaked");
        first.Disposed.Should().Be(0, "the corpus that was open is not closed by a load that failed");
        var now = (await Health(service))["corpus"]!;
        now["corpusPath"]!.Value<string>().Should().Be(Path.GetFullPath(_corpus.Root).Replace('\\', '/'));
        now["counts"]!["sources"]!.Value<int>().Should().Be(4, "the first corpus is still the open one");

        service.Dispose();
        first.Disposed.Should().Be(1, "and the last corpus is closed when the tools go away");
    }

    /// <summary>
    /// A load whose index cannot be opened, its data directory being a file, fails after the connector
    /// was built for it. Nothing else holds that connector yet, so the failed open closes it, once.
    /// </summary>
    [Fact]
    public async Task AnIndexThatCannotBeOpened_StillClosesTheConnectorItBuilt()
    {
        var dataDir = Path.Combine(Directory.GetParent(_corpus.Root)!.FullName, "data-is-a-file");
        File.WriteAllText(dataDir, "not a directory");
        var connector = new DisposeCountingConnector(_corpus.Root);
        using var service = new TestTools(_corpus.Config with { DataDir = dataDir }, () => TestCorpus.FixedNow, _ => connector);

        var act = () => service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        await act.Should().ThrowAsync<IOException>();
        connector.Disposed.Should().Be(1, "the connector the load built is closed when its index cannot be opened");
        service.IsLoaded.Should().BeFalse();
        service.Dispose();
        connector.Disposed.Should().Be(1, "and it is closed once: nothing was published that would close it again");
    }

    /// <summary>A real file system connector that counts how often it is disposed, and whose listing can be made to fail.</summary>
    private sealed class DisposeCountingConnector : ISourceConnector
    {
        private readonly FileSystemConnector _inner;

        public DisposeCountingConnector(string root) => _inner = new FileSystemConnector(root, TestConnectors.Settings());

        public int Disposed { get; private set; }

        public Func<Exception>? ListFailure { get; init; }

        public string Name => _inner.Name;

        public Task<SourceListing> ListAsync(CancellationToken cancellationToken) =>
            ListFailure != null ? throw ListFailure() : _inner.ListAsync(cancellationToken);

        public Task<DocumentPayload> FetchAsync(string id, CancellationToken cancellationToken) =>
            _inner.FetchAsync(id, cancellationToken);

        public void Dispose()
        {
            Disposed++;
            _inner.Dispose();
        }
    }
}
