using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// One index file per way of cutting pieces. A server cutting by its embedding model's tokens and one cutting by
// approximate tokens (embeddings off, or the model not on disk yet) open two files of one build, so neither empties the
// other's index under it. A file emptied and built again while a server has it open is a new generation, which that
// server's vectors notice even when its count of full-text writes comes back to the number they last saw.
public sealed class IndexPerCutTests : IDisposable
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public IndexPerCutTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        _corpus.WriteSource("a.txt", "A note.\napple apple apple");
        _corpus.WriteSource("b.txt", "A note.\napple river");
        _corpus.WriteSource("c.txt", "A note.\nstone");
        _corpus.WriteSource("d.txt", "A note.\nriver river");
    }

    public void Dispose() => _corpus.Dispose();

    /// <summary>A server whose search runs the vector list alone, with a model that cuts by its own tokens; loaded, every vector made.</summary>
    private async Task<TestTools> ByMeaningAsync(FakeLog log)
    {
        var config = _corpus.Config with { Search = new SearchWeights(0, 0, 1) };
        var tools = FakeEmbedder.Tools(config, new FakeEmbedder(counter: new WordTokenCounter()), log: log);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None).WaitAsync(_bound));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(_bound);
        return tools;
    }

    /// <summary>The keys of the passages a search by meaning finds, nearest first.</summary>
    private static async Task<List<string>> FoundAsync(TestTools tools) =>
        TestCorpus.Data(await tools.SearchAsync("apple", null, null, CancellationToken.None).WaitAsync(_bound))["passages"]!
            .Select(p => p["key"]!.Value<string>()!).ToList();

    /// <summary>
    /// A server that searches by meaning, then a second server of the same build over the same corpus with embeddings off:
    /// each opens an index of its own cut in the corpus's one folder, neither discards the other's, and the first server's
    /// vector list finds every piece it found before.
    /// </summary>
    [Fact]
    public async Task TwoServersCuttingPiecesDifferently_OpenAnIndexEach_AndTheFirstStillFindsByMeaning()
    {
        var log = new FakeLog();
        using var byMeaning = await ByMeaningAsync(log);
        var before = await FoundAsync(byMeaning);
        before.Should().HaveCount(4, "the vector list ranks every piece");

        using var byWords = new TestTools(_corpus.Config with { Embeddings = EmbeddingsMode.Off }, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await byWords.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None).WaitAsync(_bound));

        byWords.Corpus.Index.FilePath.Should().NotBe(byMeaning.Corpus.Index.FilePath, "the two servers cut pieces differently");
        Path.GetDirectoryName(byWords.Corpus.Index.FilePath).Should().Be(Path.GetDirectoryName(byMeaning.Corpus.Index.FilePath),
            "both indexes lie in the corpus's one folder");
        log.Lines.Should().NotContain(l => l.Contains("was discarded", StringComparison.Ordinal), "neither empties the other's index");
        (await FoundAsync(byMeaning)).Should().Equal(before, "the first server's index and vectors are its own");
        TestCorpus.Data(await byMeaning.GetHealthCheckAsync(CancellationToken.None).WaitAsync(_bound))["vectors"]!["embedded"]!
            .Value<int>().Should().Be(4);
    }

    /// <summary>
    /// A load deletes an index of its own build whose pieces are cut another way once no write has touched it for 14 days,
    /// saying which it is, as it deletes an index of another build; one written yesterday stays.
    /// </summary>
    [Fact]
    public async Task ALoad_DeletesAnIndexOfItsBuildCutAnotherWay_OnceUntouchedFor14Days()
    {
        var folder = DataDirectory.CorpusFolder(DataDirectory.Resolve(_corpus.DataDir), DataDirectory.CorpusIdFor(Path.GetFullPath(_corpus.Root)));
        Directory.CreateDirectory(folder);
        string Index(string cut, int daysAgo)
        {
            var path = Path.Combine(folder, DataDirectory.IndexFileName(_corpus.Config.Build, cut));
            using (CorpusStore.Open(path, _corpus.Config.Build))
            {
            }
            File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddDays(-daysAgo).UtcDateTime);
            return path;
        }
        var stale = Index("the tokens of another model, at most 400 a piece within a window of 512", 20);
        var recent = Index("the tokens of a third model, at most 400 a piece within a window of 512", 1);
        var log = new FakeLog();

        using (var tools = new TestTools(_corpus.Config with { Embeddings = EmbeddingsMode.Off }, () => TestCorpus.FixedNow, log: log))
            TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None).WaitAsync(_bound));

        File.Exists(stale).Should().BeFalse();
        File.Exists(recent).Should().BeTrue();
        log.Lines.Should().Contain($"Information: data folder: {CorpusLocation.Slashes(stale)} is an index of this build of doclens whose "
            + "pieces are cut another way and was not written for 14 days; it is deleted");
    }

    /// <summary>
    /// Another connection empties and builds again the index a server has open, as one cutting pieces otherwise would; the
    /// server's next call reads every document into it again, as many full-text writes as its first load made. The file's
    /// new generation tells the server's vectors that the pieces they knew are gone, so the vector list follows the new
    /// pieces and still finds every one.
    /// </summary>
    [Fact]
    public async Task AnIndexBuiltAgainUnderAServer_IsANewGeneration_SoItsVectorsFollowTheNewPieces()
    {
        using var byMeaning = await ByMeaningAsync(new FakeLog());
        var before = await FoundAsync(byMeaning);
        var known = byMeaning.Corpus.Meta.TextVersion;
        var cut = byMeaning.Corpus.Plan.Sizing.Cut;

        using (var other = CorpusIndex.Open(byMeaning.Corpus.Index.FilePath, _corpus.Config.Build, "another cut", TimeProvider.System,
                   CancellationToken.None))
            other.RebuiltBecause.Should().Be($"its pieces were cut by {cut}, and this load cuts them by another cut");

        (await FoundAsync(byMeaning)).Should().Equal(before);
        var now = byMeaning.Corpus.Meta.TextVersion;
        now.Writes.Should().Be(known.Writes, "the same pieces were written again, so the count alone cannot tell the two apart");
        now.Generation.Should().NotBe(known.Generation);
    }
}
