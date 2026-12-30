using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// The vector list of a search: the question embedded and compared by exact cosine with the vector of every piece,
// nearest first, merged with the keyword lists by weighted reciprocal rank fusion (k = 60). Four one-piece documents,
// each "A note." and a line of topic words, so the topic embedder's cosines are worked out by hand. With "apple",
// (1, 0, 0, 1)/√2: a.txt "apple apple apple" is 4/√20 = 0.894, b.txt "apple river" 2/√6 = 0.816, c.txt "stone"
// 1/2 and d.txt "river river" 1/√10 = 0.316. With "stone", (0, 0, 1, 1)/√2: c.txt is 1, b.txt 1/√6 = 0.408, d.txt
// 0.316 and a.txt 1/√20 = 0.224.
public sealed class VectorSearchTests : IDisposable
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public VectorSearchTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        _corpus.WriteSource("a.txt", "A note.\napple apple apple");
        _corpus.WriteSource("b.txt", "A note.\napple river");
        _corpus.WriteSource("c.txt", "A note.\nstone");
        _corpus.WriteSource("d.txt", "A note.\nriver river");
    }

    public void Dispose() => _corpus.Dispose();

    /// <summary>
    /// Tools over the corpus whose search merges at <paramref name="weights"/>, with <paramref name="embedder"/> and
    /// <paramref name="reranker"/> as their models, or the configured ones when <paramref name="real"/>; loaded, and with
    /// every vector the embedder makes before its first held batch.
    /// </summary>
    internal static async Task<TestTools> LoadedAsync(TestCorpus corpus, SearchWeights weights, IEmbedder? embedder,
        IReranker? reranker = null, TimeProvider? time = null, bool real = false)
    {
        var config = corpus.Config with { Search = weights };
        var tools = new TestTools(Composition.ForTests(config, time: time ?? TestCorpus.FixedTime,
            providers: real ? null : TopicEmbedder.Providers(embedder, reranker)));
        (await tools.LoadCorpusAsync(corpus.Root, null, CancellationToken.None)).Success.Should().BeTrue();
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(_bound);
        return tools;
    }

    internal static async Task<JObject> SearchAsync(TestTools tools, string query, int? limit = null) =>
        TestCorpus.ToJObject(await tools.SearchAsync(query, limit, null, CancellationToken.None));

    /// <summary>The documents a page names, in the order an agent reads them: its passages, then its pointers.</summary>
    internal static List<string> Sources(JObject answer) =>
        answer["data"]!["passages"]!.Concat(answer["data"]!["pointers"]!).Select(p => p["key"]!.Value<string>()!.Split('#')[0]).ToList();

    /// <summary>The searches that found each passage, in rank order.</summary>
    private static IEnumerable<string> Found(JObject answer) =>
        answer["data"]!["passages"]!.Select(p => string.Join(' ', p["found"]!.Values<string>()));

    private static IEnumerable<string> Reasons(JObject answer) => answer["meta"]!["reasons"]!.Values<string>()!;

    [Fact]
    public async Task TheVectorList_RanksEveryPieceByCosine_NearestFirst_EachByItsKey()
    {
        using var tools = await LoadedAsync(_corpus, new SearchWeights(0, 0, 1), new TopicEmbedder());

        var answer = await SearchAsync(tools, "apple");

        Sources(answer).Should().Equal("a.txt", "b.txt", "c.txt", "d.txt");
        var passages = answer["data"]!["passages"]!;
        passages[0]!["key"]!.Value<string>().Should().Be("a.txt#@1", "a vector names its piece, as keyword search does");
        passages[0]!["text"]!.Value<string>().Should().Be("A note.\napple apple apple");
        Found(answer).Should().Equal("meaning", "meaning", "meaning", "meaning");
        Reasons(answer).Should().Equal("search results are ranked, not exhaustive");
    }

    /// <summary>"stone": keyword search finds c.txt alone; the vector list ranks c, b, d, a; c scores 1/61 twice.</summary>
    [Fact]
    public async Task TheVectorList_MergesWithTheKeywordList_AsWorkedOutByHand()
    {
        using var tools = await LoadedAsync(_corpus, new SearchWeights(1, 1, 1), new TopicEmbedder());

        var answer = await SearchAsync(tools, "stone");

        Sources(answer).Should().Equal("c.txt", "b.txt", "d.txt", "a.txt");
        Found(answer).Should().Equal("words meaning", "meaning", "meaning", "meaning");
    }

    /// <summary>
    /// "apple rivr": the word list ranks a.txt and b.txt by "apple", the list with "rivr" read as "river" those and d.txt,
    /// and the vector list every piece; each passage names the lists that ranked it.
    /// </summary>
    [Fact]
    public async Task APassage_NamesEverySearchThatRankedIt()
    {
        using var tools = await LoadedAsync(_corpus, SearchWeights.Default, new TopicEmbedder());

        var answer = await SearchAsync(tools, "apple rivr");

        Sources(answer).Zip(Found(answer)).Should().BeEquivalentTo(new[]
        {
            ("a.txt", "words spelling meaning"), ("b.txt", "words spelling meaning"), ("c.txt", "meaning"), ("d.txt", "spelling meaning")
        });
    }

    [Fact]
    public async Task APieceWithoutAVectorYet_IsNotInTheVectorList()
    {
        // The first batch, the four documents, goes through; the next waits.
        using var gate = new SemaphoreSlim(1);
        using var tools = await LoadedAsync(_corpus, new SearchWeights(0, 0, 1), new TopicEmbedder { Gate = gate });
        _corpus.WriteSource("e.txt", "A note.\napple apple apple apple");

        var answer = await SearchAsync(tools, "apple");

        Sources(answer).Should().Equal(new[] { "a.txt", "b.txt", "c.txt", "d.txt" }, "e.txt, nearest of all, has no vector yet");
        Reasons(answer).Should().Contain("corpus-wide: 1 piece is still waiting for vectors, which are made in the background");
        gate.Release(10);
    }

    [Fact]
    public async Task AListOfWeight0_IsNotRun_SoTheQuestionIsNeverEmbedded()
    {
        var embedder = new TopicEmbedder();
        using (var tools = await LoadedAsync(_corpus, new SearchWeights(1, 1, 0), embedder))
            await SearchAsync(tools, "apple");
        embedder.Questions.Should().Be(0);

        using (var tools = await LoadedAsync(_corpus, SearchWeights.Default, embedder))
            await SearchAsync(tools, "apple");
        embedder.Questions.Should().Be(1, "the question is embedded once a search, on the embedder's lane for questions");
    }

    /// <summary>
    /// With embeddings off, or a model that is not on disk, there is no vector list: the answer is the keyword and fuzzy
    /// lists' merge, exactly as with the vector list's weight at 0. With a model not on disk its reasons are the ones it
    /// had, the corpus-wide one among them saying no vector is made; with embeddings off they say so after the reason
    /// every ranked answer gives.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoVectorList_LeavesTheKeywordAndFuzzyAnswerUnchanged(bool modelNotOnDisk)
    {
        JObject without, with;
        using (var tools = await LoadedAsync(_corpus, new SearchWeights(1, 1, 0), null, real: modelNotOnDisk))
            without = await SearchAsync(tools, "apple rivr");
        using (var tools = await LoadedAsync(_corpus, SearchWeights.Default, null, real: modelNotOnDisk))
            with = await SearchAsync(tools, "apple rivr");

        Sources(with).Should().BeEquivalentTo(new[] { "a.txt", "b.txt", "d.txt" }, "d.txt is found through the correction of rivr");
        with["data"]!.ToString().Should().Be(without["data"]!.ToString());
        if (modelNotOnDisk)
        {
            Reasons(with).Should().Equal(Reasons(without));
            Reasons(with).Should().Contain(r => r.Contains("no vector, and none is made", StringComparison.Ordinal));
        }
        else
        {
            var reasons = Reasons(without).ToList();
            reasons.Insert(1, "no piece was found by meaning: DOCLENS_EMBEDDINGS is off");
            Reasons(with).Should().Equal(reasons);
        }
    }

    [Fact]
    public async Task AQuestionTheModelCannotEmbed_LeavesTheKeywordLists_AndSaysWhy()
    {
        using var tools = await LoadedAsync(_corpus, SearchWeights.Default, new TopicEmbedder { FailQuestions = true });

        var answer = await SearchAsync(tools, "apple");

        Sources(answer).Should().Equal("a.txt", "b.txt");
        Reasons(answer).Should().Equal("search results are ranked, not exhaustive",
            "no piece was found by meaning: the question could not be embedded (ProviderException: the fake model refused the question)");
        answer["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
    }
}
