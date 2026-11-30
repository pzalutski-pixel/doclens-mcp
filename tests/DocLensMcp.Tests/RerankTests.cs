using FluentAssertions;

namespace DocLensMcp.Tests;

// The rerank step: with a reranker on, the first 30 merged pieces are read with the question and put in the order of the
// reranker's scores; the pieces after them keep their places. The fake reranker scores each passage by its place among
// those it is given, so its order is the merged order turned around. A reranker that runs out of its time box or fails
// leaves the merged order, and the answer says why. The vector list alone ranks "apple" a, b, c, d (VectorSearchTests).
public sealed class RerankTests : IDisposable
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public RerankTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        _corpus.WriteSource("a.txt", "A note.\napple apple apple");
        _corpus.WriteSource("b.txt", "A note.\napple river");
        _corpus.WriteSource("c.txt", "A note.\nstone");
        _corpus.WriteSource("d.txt", "A note.\nriver river");
    }

    public void Dispose() => _corpus.Dispose();

    private static readonly SearchWeights _vectorOnly = new(0, 0, 1);

    [Fact]
    public async Task TheReranker_ReordersTheMergedPieces_ByItsScores_ReadingEachWithItsText()
    {
        var reranker = new FakeReranker();
        using var tools = await VectorSearchTests.LoadedAsync(_corpus, _vectorOnly, new TopicEmbedder(), reranker);

        var answer = await VectorSearchTests.SearchAsync(tools, "apple");

        VectorSearchTests.Sources(answer).Should().Equal("d.txt", "c.txt", "b.txt", "a.txt");
        reranker.Calls.Should().ContainSingle().Which.Should().Equal(
            "A note.\napple apple apple", "A note.\napple river", "A note.\nstone", "A note.\nriver river");
        answer["meta"]!["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive");
    }

    [Fact]
    public async Task TheReranker_ReadsTheFirst30MergedPieces_AndThoseAfterKeepTheirPlaces()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        var names = Enumerable.Range(1, 35).Select(i => $"p{i:00}.txt").ToList();
        foreach (var name in names)
            _corpus.WriteSource(name, "A note.\napple");
        var reranker = new FakeReranker();
        using var tools = await VectorSearchTests.LoadedAsync(_corpus, new SearchWeights(1, 0, 0), null, reranker);

        var answer = await VectorSearchTests.SearchAsync(tools, "apple", limit: 40);

        reranker.Calls.Should().ContainSingle().Which.Should().HaveCount(SearchRerank.Candidates);
        // Every piece scores alike for keyword search, so they merge in document order.
        VectorSearchTests.Sources(answer).Should().Equal(names.Take(30).Reverse().Concat(names.Skip(30)));
    }

    [Fact]
    public async Task AReranker_ThatRunsOutOfItsTimeBox_LeavesTheMergedOrder_AndSaysSo()
    {
        using var held = new SemaphoreSlim(0);
        var reranker = new FakeReranker { Gate = held };
        var clock = new ManualTimeProvider();
        using var tools = await VectorSearchTests.LoadedAsync(_corpus, _vectorOnly, new TopicEmbedder(), reranker, clock);

        var searching = VectorSearchTests.SearchAsync(tools, "apple");
        await reranker.Started.Task.WaitAsync(_bound);
        clock.Expire();
        var answer = await searching.WaitAsync(_bound);

        VectorSearchTests.Sources(answer).Should().Equal("a.txt", "b.txt", "c.txt", "d.txt");
        answer["meta"]!["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive",
            "reranking ran out of its 1.5 seconds, so the pieces are in the order the merged lists gave them");
    }

    [Fact]
    public async Task AReranker_ThatFails_LeavesTheMergedOrder_AndSaysWhy()
    {
        using var tools = await VectorSearchTests.LoadedAsync(_corpus, _vectorOnly, new TopicEmbedder(), new FakeReranker { Fail = true });

        var answer = await VectorSearchTests.SearchAsync(tools, "apple");

        VectorSearchTests.Sources(answer).Should().Equal("a.txt", "b.txt", "c.txt", "d.txt");
        answer["meta"]!["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive",
            "reranking failed (ProviderException: the fake reranker refused the pairs), so the pieces are in the order the merged lists gave them");
    }
}
