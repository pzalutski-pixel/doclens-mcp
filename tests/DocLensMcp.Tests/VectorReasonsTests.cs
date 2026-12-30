using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// With no model there are no vectors, and nothing throws: embeddings off, an endpoint that cannot be used, a profile's
// file not downloaded or not its own, and a model that does not load each leave the worker idle, and health_check says
// why, as a ranked answer does whenever its vector list has a weight. A
// local model's tokenizer sizes the pieces, within the room the piece's title and heading path leave in the model's
// window, and the index records which counter cut it, so a load that counts otherwise cuts the corpus again.
public sealed class VectorReasonsTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private static async Task<JToken> Vectors(TestTools tools) =>
        TestCorpus.Data(await tools.GetHealthCheckAsync(CancellationToken.None).WaitAsync(_bound))["vectors"]!;

    private static async Task<string[]> SearchReasons(TestTools tools) =>
        TestCorpus.Meta(await tools.SearchAsync("heartbeats", null, null, CancellationToken.None).WaitAsync(_bound))["reasons"]!
            .Values<string>().Select(r => r!).ToArray();

    private async Task<TestTools> LoadedAsync(TestTools tools)
    {
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None).WaitAsync(_bound));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(_bound);
        return tools;
    }

    /// <summary>With the defaults and no model on disk, every piece is said to have no vector, and why, and no cache is made.</summary>
    [Fact]
    public async Task AModelNotDownloaded_LeavesEveryPieceWithoutAVector_AndSaysHowToGetIt()
    {
        using var tools = await LoadedAsync(_corpus.NewTools());

        var missing = "bge-small-en-v1.5-f16.gguf is not downloaded yet; `doclens models` or `npx -y doclens-mcp models` downloads it";
        (await Vectors(tools)).ToString(Newtonsoft.Json.Formatting.None).Should().Be(TestCorpus.Compact(
            "{'profile':null,'identity':null,'embedded':0,'waiting':8,'problem':'" + missing + "'}"));
        (await SearchReasons(tools)).Should().Equal("search results are ranked, not exhaustive",
            "corpus-wide: 8 pieces have no vector, and none is made: " + missing);
        TestCorpus.Meta(await tools.MapAsync(CancellationToken.None))["completeness"]!.Value<string>().Should().Be("complete",
            "an exact answer does not rank by vectors");
        Directory.GetFiles(_corpus.DataDir, "*vectors-*.db", SearchOption.AllDirectories).Should().BeEmpty();
    }

    /// <summary>A file in DOCLENS_MODEL_DIR that is not the profile's is refused, left as it is, and named as the reason.</summary>
    [Fact]
    public async Task AModelFileThatIsNotTheProfiles_IsTheReason()
    {
        var models = Path.Combine(_corpus.FixtureDir, "models");
        Directory.CreateDirectory(models);
        File.WriteAllBytes(Path.Combine(models, "bge-small-en-v1.5-f16.gguf"), new byte[1024]);
        using var tools = await LoadedAsync(new TestTools(_corpus.Config with { ModelDir = models }, () => TestCorpus.FixedNow));

        var vectors = await Vectors(tools);
        vectors["problem"]!.Value<string>().Should().Be("the file is 1024 bytes and the profile's is 67308128");
        vectors["waiting"]!.Value<int>().Should().Be(8);
        (await SearchReasons(tools)).Should().Equal("search results are ranked, not exhaustive",
            "corpus-wide: 8 pieces have no vector, and none is made: the file is 1024 bytes and the profile's is 67308128");
        new FileInfo(Path.Combine(models, "bge-small-en-v1.5-f16.gguf")).Length.Should().Be(1024);
    }

    /// <summary>A model that does not load runs no batch; the failure is the reason, and the load itself succeeds.</summary>
    [Fact]
    public async Task AModelThatDoesNotLoad_RunsNoBatch_AndIsTheReason()
    {
        var embedder = new FakeEmbedder(loadFailure: new ProviderException("fake-embedder did not load: its weights are torn"));
        using var tools = await LoadedAsync(FakeEmbedder.Tools(_corpus.Config, embedder));

        embedder.Batches.Should().Be(0);
        (await Vectors(tools)).ToString(Newtonsoft.Json.Formatting.None).Should().Be(TestCorpus.Compact(
            "{'profile':null,'identity':null,'embedded':0,'waiting':8,'problem':'fake-embedder did not load: its weights are torn'}"));
        (await SearchReasons(tools)).Should().Equal("search results are ranked, not exhaustive",
            "corpus-wide: 8 pieces have no vector, and none is made: fake-embedder did not load: its weights are torn");
    }

    /// <summary>
    /// With embeddings off nothing waits for a vector, and a search whose vector list has a weight says the list found
    /// nothing because embeddings are off; health_check says they are off.
    /// </summary>
    [Fact]
    public async Task EmbeddingsOff_IsTheSearchsReasonForAnEmptyVectorList_AndHealthSaysTheyAreOff()
    {
        using var tools = await LoadedAsync(new TestTools(_corpus.Config with { Embeddings = EmbeddingsMode.Off }, () => TestCorpus.FixedNow));

        (await Vectors(tools)).ToString(Newtonsoft.Json.Formatting.None).Should().Be(TestCorpus.Compact(
            "{'profile':null,'identity':null,'embedded':0,'waiting':0,'problem':'DOCLENS_EMBEDDINGS is off'}"));
        (await SearchReasons(tools)).Should().Equal("search results are ranked, not exhaustive",
            "no piece was found by meaning: DOCLENS_EMBEDDINGS is off");
    }

    /// <summary>With embeddings off and the vector list's weight 0, no vector list runs, and a search says nothing of vectors.</summary>
    [Fact]
    public async Task EmbeddingsOff_WithTheVectorWeightAtZero_StatesNoVectorReason()
    {
        var config = _corpus.Config with { Embeddings = EmbeddingsMode.Off, Search = SearchWeights.Default with { Vector = 0 } };
        using var tools = await LoadedAsync(new TestTools(config, () => TestCorpus.FixedNow));

        (await SearchReasons(tools)).Should().Equal("search results are ranked, not exhaustive");
    }

    /// <summary>An endpoint configured without its URL and model leaves no embedder, and a search says why its vector list found nothing.</summary>
    [Fact]
    public async Task AnEndpointThatCannotBeUsed_IsTheSearchsReasonForAnEmptyVectorList()
    {
        using var tools = await LoadedAsync(new TestTools(_corpus.Config with { Embeddings = EmbeddingsMode.Endpoint }, () => TestCorpus.FixedNow));

        (await SearchReasons(tools)).Should().Equal("search results are ranked, not exhaustive",
            "no piece was found by meaning: DOCLENS_EMBEDDINGS=endpoint requires DOCLENS_EMBED_ENDPOINT and DOCLENS_EMBED_MODEL");
    }

    /// <summary>Before any corpus is open, health_check has no vectors to report.</summary>
    [Fact]
    public async Task BeforeALoad_HealthCheckReportsNoVectors()
    {
        using var tools = _corpus.NewTools();

        (await Vectors(tools)).Type.Should().Be(JTokenType.Null);
    }

    /// <summary>A token counter of one token a word, and the two special tokens a model adds, in a window of 64.</summary>
    private sealed class WordTokens : IModelTokenCounter
    {
        public int TokenLimit => 64;

        public int Count(ReadOnlySpan<char> text) => text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + 2;
    }

    /// <summary>
    /// A model's tokenizer cuts a long section into pieces that fit its window with their title and heading path; the
    /// approximate cut took it whole. A load that counts otherwise cuts the corpus again into an index of its own cut,
    /// beside the approximate one, which it leaves as it was.
    /// </summary>
    [Fact]
    public async Task AModelsTokenCounter_CutsTheCorpusAgain_IntoPiecesThatFitItsWindow()
    {
        var words = string.Join(' ', Enumerable.Range(1, 100).Select(i => $"word{i}"));
        _corpus.WriteSource("docs/long.md", $"# Long\n\n## Body\n\n{words}.\n");
        int approximate;
        string approximateIndex;
        using (var off = await LoadedAsync(new TestTools(_corpus.Config with { Embeddings = EmbeddingsMode.Off }, () => TestCorpus.FixedNow)))
        {
            approximate = off.Corpus.Units.InSource("docs/long.md").Count(u => u.Text.Length > 0);
            approximateIndex = off.Corpus.Index.FilePath;
        }
        var log = new FakeLog();
        var counter = new WordTokens();
        using var tools = await LoadedAsync(FakeEmbedder.Tools(_corpus.Config, new FakeEmbedder(counter: counter), log: log));

        var pieces = tools.Corpus.Units.InSource("docs/long.md").Where(u => u.Text.Length > 0).ToList();
        approximate.Should().Be(1, "100 words are about 150 approximate tokens, under the 400 a piece holds");
        pieces.Should().HaveCount(2);
        pieces.Should().OnlyContain(p => counter.Count(EmbeddedText.Of("Long", p.HeadingPath, p.TableHeader, p.Text)) <= 64 + 2,
            "each piece fits the window with its header, the special tokens counted once for each");
        tools.Corpus.Index.FilePath.Should().NotBe(approximateIndex, "pieces cut by the model's tokens are kept in an index of that cut");
        File.Exists(approximateIndex).Should().BeTrue();
        log.Lines.Should().NotContain(line => line.Contains("was discarded", StringComparison.Ordinal), "no index is emptied for another cut");
    }

    /// <summary>
    /// The room a piece is given is the window less the prompt and its header, at most the size limit; the header is
    /// charged at most half the window, so however long a title or heading path is, a piece keeps the other half.
    /// </summary>
    [Fact]
    public void ThePieceLimit_LeavesRoomForThePromptAndTheHeader()
    {
        var sizing = new PieceSizing(new ModelTokenCounter(new WordTokens()), 400, 64, "search_document: ", "words");

        sizing.LimitFor("Title", "A / B", null).Should().Be(64 - 7, "the prompt, title and heading path are 5 words, and 2 special tokens");
        sizing.LimitFor(string.Join(' ', Enumerable.Repeat("long", 60)), "", null).Should().Be(32);
        PieceSizing.Approximate.LimitFor("Title", "A / B", null).Should().Be(400);
        sizing.Cut.Should().Be("words, at most 400 a piece within a window of 64");

        var wide = new PieceSizing(new ModelTokenCounter(new WordTokens()), 400, 512, "", "words");
        wide.LimitFor("Title", string.Join(" / ", Enumerable.Repeat("Heading", 60)), null).Should().Be(512 - 122,
            "a header of 122 tokens, 120 words and 2 special tokens, is under half the window and is charged whole");
        wide.LimitFor(string.Join(' ', Enumerable.Repeat("long", 5000)), "", null).Should().Be(256,
            "a title of 5,000 words is charged half the window, not the whole of it");
    }

    /// <summary>
    /// A text file that does not wrap its lines holds a paragraph on one line. That line is no title: the document is
    /// called by its file name, as one with no title is, so the paragraph is neither in every piece's header nor
    /// shrinking every piece to the room it leaves.
    /// </summary>
    [Fact]
    public async Task AOneLineParagraphOfPlainText_IsNoTitle_AndLeavesItsPiecesTheirRoom()
    {
        var words = string.Join(' ', Enumerable.Range(1, 300).Select(i => $"word{i}"));
        _corpus.WriteSource("docs/notes.txt", words + "\n");
        var counter = new WordTokens();
        using var tools = await LoadedAsync(FakeEmbedder.Tools(_corpus.Config, new FakeEmbedder(counter: counter)));

        tools.Corpus.Sources.Find("docs/notes.txt")!.Title.Should().Be("notes");
        var pieces = tools.Corpus.Units.InSource("docs/notes.txt").ToList();
        pieces.Should().HaveCount(6, "the header \"notes\" leaves 61 of the 64 tokens, which hold 59 words and the 2 special tokens");
        pieces.Should().OnlyContain(p => counter.Count(EmbeddedText.Of("notes", p.HeadingPath, p.TableHeader, p.Text)) <= 64 + 2);
    }
}
