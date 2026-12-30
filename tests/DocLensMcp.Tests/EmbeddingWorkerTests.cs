using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Every piece with text gets a vector from the embedding model in the background, so no tool call waits for the model.
// A load and a sync that leaves a piece without one start a run; it takes the corpus turn to choose and lease a batch,
// lets it go while the model embeds, and takes it again to store. Vectors are kept in a cache beside the index by the
// profile and the text they were made from, so an index rebuilt for any reason embeds nothing already embedded, and a
// lease in the cache keeps two servers on one corpus, whatever index each has, from embedding the same text.
public sealed class EmbeddingWorkerTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private async Task<TestTools> LoadedAsync(FakeEmbedder embedder, DocLensConfig? config = null, TimeProvider? time = null)
    {
        var tools = FakeEmbedder.Tools(config ?? _corpus.Config, embedder, time);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None).WaitAsync(_bound));
        return tools;
    }

    private static Task Settled(TestTools tools) => tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(_bound);

    private static async Task<JToken> Vectors(TestTools tools) =>
        TestCorpus.Data(await tools.GetHealthCheckAsync(CancellationToken.None).WaitAsync(_bound))["vectors"]!;

    /// <summary>Waits, within <see cref="_bound"/>, until <paramref name="condition"/> holds.</summary>
    internal static async Task Eventually(Func<bool> condition, string what)
    {
        for (var waited = TimeSpan.Zero; waited < _bound; waited += TimeSpan.FromMilliseconds(10))
        {
            if (condition())
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
        condition().Should().BeTrue(what);
    }

    /// <summary>Twelve more notes, one piece each, so the corpus holds 20 texts: batches of 8, 8 and 4.</summary>
    private void WriteNotes()
    {
        for (var i = 1; i <= 12; i++)
            _corpus.WriteSource($"notes/n{i:00}.md", $"Note {i} says the queue drains in {i} minutes.\n");
    }

    /// <summary>A load embeds each text once, with its title and heading path; an edit embeds the piece it changed and no other.</summary>
    [Fact]
    public async Task EveryPiece_IsEmbeddedOnce_AndAnEditEmbedsOnlyThePieceItChanged()
    {
        var embedder = new FakeEmbedder();
        using var tools = await LoadedAsync(embedder);
        await Settled(tools);

        embedder.Texts.Should().HaveCount(8).And.OnlyHaveUniqueItems();
        embedder.Texts.Should().Contain("Workers\nWorkers / Capacity\nEach worker runs one job at a time.");
        (await Vectors(tools)).ToString(Newtonsoft.Json.Formatting.None).Should().Be(TestCorpus.Compact(
            "{'profile':'fake-embedder','identity':'f00df00df00d0001','embedded':8,'waiting':0,'problem':null}"));

        _corpus.WriteSource("docs/workers.md", _corpus.ReadSource("docs/workers.md")
            .Replace("Each worker runs one job at a time.", "Each worker runs two jobs at a time.", StringComparison.Ordinal));
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        await Settled(tools);

        embedder.Texts.Should().HaveCount(9, "the edit changed one piece");
        embedder.Texts[^1].Should().Be("Workers\nWorkers / Capacity\nEach worker runs two jobs at a time.");
        (await Vectors(tools))["embedded"]!.Value<int>().Should().Be(8);
        tools.Corpus.Vectors.Index!.Count.Should().Be(8, "the old text's vector left the index with the text");

        _corpus.WriteSource("docs/queues.md", "# Queues\n\nA queue drains oldest first.\n");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        await Settled(tools);

        embedder.Texts.Should().HaveCount(10, "the new document holds one piece");
        embedder.Texts[^1].Should().Be("Queues\nQueues\nA queue drains oldest first.");
        (await Vectors(tools))["embedded"]!.Value<int>().Should().Be(9);
    }

    /// <summary>
    /// A removed document's pieces leave the index, and nothing is embedded for the removal; when it comes back its vectors
    /// are the cache's.
    /// </summary>
    [Fact]
    public async Task ADeletedDocument_TakesItsVectorsOutOfTheIndex()
    {
        var embedder = new FakeEmbedder();
        using var tools = await LoadedAsync(embedder);
        await Settled(tools);
        var glossary = tools.Corpus.Units.InSource("notes/glossary.md").Single().EmbedKey;
        var text = _corpus.ReadSource("notes/glossary.md");

        _corpus.DeleteSource("notes/glossary.md");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        await Settled(tools);

        embedder.Texts.Should().HaveCount(8);
        tools.Corpus.Vectors.Index!.Contains(glossary).Should().BeFalse();
        tools.Corpus.Vectors.Index.Count.Should().Be(7);
        (await Vectors(tools))["embedded"]!.Value<int>().Should().Be(7);

        _corpus.WriteSource("notes/glossary.md", text);
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        await Settled(tools);
        embedder.Texts.Should().HaveCount(8, "its text was embedded before it was removed");
        tools.Corpus.Vectors.Index.Contains(glossary).Should().BeTrue();
    }

    /// <summary>A new build of doclens rebuilds its index; every vector comes from the cache beside it.</summary>
    [Fact]
    public async Task AnIndexRebuiltForAnotherBuild_TakesEveryVectorFromTheCache()
    {
        var first = new FakeEmbedder();
        using (var tools = await LoadedAsync(first))
            await Settled(tools);
        var second = new FakeEmbedder();
        using var rebuilt = await LoadedAsync(second, _corpus.Config with { Build = "0.0.0/another-build" });
        await Settled(rebuilt);

        first.Texts.Should().HaveCount(8);
        second.Batches.Should().Be(0, "every text was embedded before, and the cache keeps it whatever index asks");
        (await Vectors(rebuilt))["embedded"]!.Value<int>().Should().Be(8);
        var folder = _corpus.Folder;
        Directory.GetFiles(folder, "*.db").Select(Path.GetFileName).Should().HaveCount(3)
            .And.ContainSingle(name => name == "vectors-f00df00df00d-v2.db");
    }

    /// <summary>Another profile embeds every text again, into a cache of its own, and the first profile's stays as it was.</summary>
    [Fact]
    public async Task AnotherProfile_EmbedsEveryTextAgain_AndNeverReadsTheFirstProfilesVectors()
    {
        var first = new FakeEmbedder("aaaaaaaaaaaa0001");
        using (var tools = await LoadedAsync(first))
            await Settled(tools);
        var other = new FakeEmbedder("bbbbbbbbbbbb0002");
        using (var tools = await LoadedAsync(other))
        {
            await Settled(tools);
            (await Vectors(tools))["identity"]!.Value<string>().Should().Be("bbbbbbbbbbbb0002");
        }
        var again = new FakeEmbedder("aaaaaaaaaaaa0001");
        using (var tools = await LoadedAsync(again))
            await Settled(tools);

        first.Texts.Should().HaveCount(8);
        other.Texts.Should().HaveCount(8, "no vector of the first profile is the second's");
        again.Batches.Should().Be(0, "the first profile's cache still holds every one of its vectors");
        var folder = _corpus.Folder;
        Directory.GetFiles(folder, "vectors-*.db").Select(Path.GetFileName).Order(StringComparer.Ordinal).Should()
            .Equal("vectors-aaaaaaaaaaaa-v2.db", "vectors-bbbbbbbbbbbb-v2.db");
    }

    /// <summary>
    /// The run lets the turn go while the model embeds: a call holding the turn keeps the batch from being stored, and a
    /// call made while a batch is embedded answers at once, saying how many pieces still wait.
    /// </summary>
    [Fact]
    public async Task TheRun_StoresEachBatchUnderTheTurn_AndACallIsAnsweredWhileTheModelEmbeds()
    {
        WriteNotes();
        using var gate = new SemaphoreSlim(0);
        var embedder = new FakeEmbedder { Gate = gate };
        using var tools = await LoadedAsync(embedder);
        await Eventually(() => embedder.Batches == 1, "the run began its first batch");

        var call = await tools.Composed.Sync.TakeTurnAsync(CancellationToken.None).WaitAsync(_bound);
        gate.Release(1);
        await Eventually(() => embedder.Texts.Count == 8, "the model embedded the first batch");
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        tools.Corpus.Vectors.EmbeddedPieces.Should().Be(0, "the batch is stored only once the call holding the turn lets it go");
        call.Dispose();
        await Eventually(() => embedder.Batches == 2, "the run began its second batch");

        var meta = TestCorpus.Meta(await tools.SearchAsync("heartbeats", null, null, CancellationToken.None).WaitAsync(_bound));
        meta["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive",
            "corpus-wide: 12 pieces are still waiting for vectors, which are made in the background");

        gate.Release(2);
        await Settled(tools);
        embedder.BatchSizes.Should().Equal(8, 8, 4);
        TestCorpus.Meta(await tools.SearchAsync("heartbeats", null, null, CancellationToken.None))["reasons"]!.Values<string>()
            .Should().Equal("search results are ranked, not exhaustive");
    }

    /// <summary>A failed batch pauses the run on the one clock, 30 seconds and then twice as long, and is tried again in halves.</summary>
    [Fact]
    public async Task AFailedBatch_PausesOnTheClock_LongerEachTime_AndIsTriedAgain()
    {
        var clock = new SteppedClock();
        var embedder = new FakeEmbedder();
        embedder.FailNext(2);
        using var tools = await LoadedAsync(embedder, time: clock);
        await Settled(tools);

        var failed = "the embedding model's last batch failed and is tried again in the background: the fake model refused the batch";
        (await Vectors(tools))["problem"]!.Value<string>().Should().Be(failed);
        TestCorpus.Meta(await tools.SearchAsync("heartbeats", null, null, CancellationToken.None))["reasons"]!.Values<string>()
            .Should().Equal("search results are ranked, not exhaustive", "corpus-wide: 8 pieces are still waiting for vectors: " + failed);

        clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        embedder.Batches.Should().Be(1, "the first pause is 30 seconds");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually(() => embedder.Batches == 2, "the batch was tried again after the pause");
        await Settled(tools);
        clock.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        embedder.Batches.Should().Be(2, "the second pause in a row is 60 seconds");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually(() => embedder.Texts.Count == 8, "every text was embedded once the model answered");
        await Settled(tools);

        embedder.BatchSizes.Should().Equal(8, 4, 4, 2, 2);
        (await Vectors(tools))["problem"]!.Type.Should().Be(JTokenType.Null);
    }

    /// <summary>A switch to another corpus and shutdown each cancel the batch the model is embedding.</summary>
    [Fact]
    public async Task ACorpusSwitch_AndShutdown_StopTheRunThroughItsToken()
    {
        using var gate = new SemaphoreSlim(0);
        var embedder = new FakeEmbedder { Gate = gate };
        using var handbook = TestCorpus.CopyExample("handbook");
        var tools = await LoadedAsync(embedder);
        await Eventually(() => embedder.Batches == 1, "the run began its first batch");

        TestCorpus.Data(await tools.LoadCorpusAsync(handbook.Root, null, CancellationToken.None).WaitAsync(_bound));
        embedder.Cancellations.Should().Be(1, "the switch stopped the first corpus's run");
        await Eventually(() => embedder.Batches == 2, "the new corpus's run began");

        tools.Dispose();
        embedder.Cancellations.Should().Be(2, "shutdown stopped the second run");
        embedder.Texts.Should().BeEmpty();
    }

    /// <summary>Two servers on one corpus lease their batches apart: each text is embedded once, and each server holds every vector.</summary>
    [Fact]
    public async Task TwoServersOnOneCorpus_EmbedEachTextOnce()
    {
        WriteNotes();
        using var gateA = new SemaphoreSlim(0);
        using var gateB = new SemaphoreSlim(0);
        var a = new FakeEmbedder { Gate = gateA };
        var b = new FakeEmbedder { Gate = gateB };
        using var first = await LoadedAsync(a);
        await Eventually(() => a.Batches == 1, "the first server leased its first batch");
        using var second = await LoadedAsync(b);
        await Eventually(() => b.Batches == 1, "the second server leased a batch of its own");

        gateA.Release(10);
        gateB.Release(10);
        await Settled(first);
        await Settled(second);

        a.Texts.Concat(b.Texts).Should().HaveCount(20).And.OnlyHaveUniqueItems();
        a.BatchSizes[0].Should().Be(8);
        b.BatchSizes[0].Should().Be(8);
        (await Vectors(first))["embedded"]!.Value<int>().Should().Be(20);
        (await Vectors(second))["embedded"]!.Value<int>().Should().Be(20);
    }

    /// <summary>
    /// Three servers of one folder, each set to list other files of it and so with an index of its own, share the vectors: at
    /// once and after edits, each text is embedded once, by one of them, and each server holds every vector its pieces need.
    /// </summary>
    [Fact]
    public async Task ServersThatListOtherFiles_EmbedEachTextOnceBetweenThem()
    {
        WriteNotes();
        var embedders = Enumerable.Range(0, 3).Select(_ => new FakeEmbedder { Gate = new SemaphoreSlim(0) }).ToList();
        var configs = new[]
        {
            _corpus.Config, _corpus.Config with { ExcludeGlobs = new[] { "docs/**" } },
            _corpus.Config with { IncludeGlobs = new[] { "**/*.md" }, ExcludeGlobs = new[] { "notes/n1*" } }
        };
        var servers = new List<TestTools>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                servers.Add(await LoadedAsync(embedders[i], configs[i]));
                var embedder = embedders[i];
                // The third finds the last four texts; each batch is held until every server has leased what it could.
                await Eventually(() => embedder.Batches == 1, "the server leased a batch of its own");
            }
            servers.Select(s => s.Corpus.Index.FilePath).Should().OnlyHaveUniqueItems();
            foreach (var embedder in embedders)
                embedder.Gate!.Release(100);
            await SettledWithEveryVectorAsync(servers);
            embedders.SelectMany(e => e.Texts).Should().HaveCount(20).And.OnlyHaveUniqueItems();

            for (var edit = 1; edit <= 5; edit++)
            {
                _corpus.WriteSource("notes/n01.md", $"Note 1 now says the queue drains in {edit * 100} minutes.\n");
                foreach (var server in servers)
                    TestCorpus.Data(await server.MapAsync(CancellationToken.None).WaitAsync(_bound));
                await SettledWithEveryVectorAsync(servers);
            }
            embedders.SelectMany(e => e.Texts).Should().HaveCount(25).And.OnlyHaveUniqueItems();
        }
        finally
        {
            servers.ForEach(s => s.Dispose());
            embedders.ForEach(e => e.Gate!.Dispose());
        }
    }

    private static async Task SettledWithEveryVectorAsync(IReadOnlyList<TestTools> servers)
    {
        foreach (var server in servers)
        {
            await Settled(server);
            (await Vectors(server))["waiting"]!.Value<int>().Should().Be(0);
        }
    }

    /// <summary>A text another holder's live lease covers is left to it; one whose lease expired is taken over.</summary>
    [Fact]
    public async Task ALiveLeaseIsLeftToItsHolder_AndAnExpiredOneIsTakenOver()
    {
        string[] keys;
        using (var off = new TestTools(_corpus.Config with { Embeddings = EmbeddingsMode.Off }, () => TestCorpus.FixedNow))
        {
            TestCorpus.Data(await off.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
            keys = off.Corpus.Embeddings.TextKeys().Select(k => k.Key).Order(StringComparer.Ordinal).ToArray();
        }
        var embedder = new FakeEmbedder();
        var file = Path.Combine(_corpus.Folder, DataDirectory.VectorCacheFileName(embedder.Identity));
        using (var cache = new VectorCache(file, embedder.Identity, _ => { }))
        {
            var now = Timestamps.Format(TestCorpus.FixedNow.AddHours(-1));
            cache.Claim(new[] { (keys[0], 8) }, "another server", now, Timestamps.Format(TestCorpus.FixedNow.AddMinutes(-1)));
            cache.Claim(new[] { (keys[1], 8) }, "another server", now, Timestamps.Format(TestCorpus.FixedNow.AddHours(1)));
        }
        using var tools = await LoadedAsync(embedder);

        await Eventually(() => embedder.Texts.Count == 7, "every text but the one leased elsewhere was embedded");
        // The model is handed the batch before its vectors are stored, so the health check, which waits its turn
        // behind the store, is asked until it counts them.
        var vectors = await Vectors(tools);
        for (var waited = TimeSpan.Zero; vectors["embedded"]!.Value<int>() != 7 && waited < _bound; waited += TimeSpan.FromMilliseconds(10))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10));
            vectors = await Vectors(tools);
        }
        vectors["embedded"]!.Value<int>().Should().Be(7);
        vectors["waiting"]!.Value<int>().Should().Be(1, "the live lease's holder is embedding it");
        tools.Corpus.Vectors.Index!.Contains(keys[0]).Should().BeTrue("an expired lease is anyone's to take over");
        tools.Corpus.Vectors.Index.Contains(keys[1]).Should().BeFalse();
    }
}
