using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A search's ranking may move between its pages while no document changes: the pieces gain their vectors in the
/// background, or the reranker finishes for one page and runs out of its time for the next. The next page then goes on
/// from the ranking as it is now, leaves out every piece the pages before showed and says the ranking moved, so no piece
/// shows twice and none is passed over. Six documents hold "quokka" once in as many words, so keyword search ranks them
/// alike, by document, a to f; each has one apple fewer than the one before, so the topic embedder puts the question
/// "quokka" nearest f and furthest from a, and the vector list, weighted twice the keyword list, turns the order round.
/// </summary>
public sealed class ARankingThatMovesTests : IDisposable
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private static readonly string[] _names = { "a", "b", "c", "d", "e", "f" };

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public ARankingThatMovesTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        for (var n = 0; n < _names.Length; n++)
        {
            var words = Enumerable.Repeat("apple", _names.Length - 1 - n).Concat(Enumerable.Repeat("plain", n));
            _corpus.WriteSource($"{_names[n]}.txt", $"A quokka note.\n{string.Join(' ', words)}");
        }
    }

    public void Dispose() => _corpus.Dispose();

    private async Task<TestTools> LoadedAsync(SearchWeights weights, IEmbedder embedder, IReranker? reranker = null, TimeProvider? time = null)
    {
        var config = _corpus.Config with { Search = weights };
        var tools = new TestTools(Composition.ForTests(config, time: time ?? TestCorpus.FixedTime,
            providers: TopicEmbedder.Providers(embedder, reranker)));
        (await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None)).Success.Should().BeTrue();
        return tools;
    }

    private static async Task<JObject> Page(TestTools tools, int limit, string? cursor) =>
        TestCorpus.ToJObject(await tools.SearchAsync("quokka", limit, cursor, CancellationToken.None).WaitAsync(_bound));

    private static string? Next(JObject page) =>
        page["meta"]!["nextCursor"]!.Type == JTokenType.Null ? null : page["meta"]!["nextCursor"]!.Value<string>();

    private static List<string> Shown(JObject page)
    {
        page["success"]!.Value<bool>().Should().BeTrue($"the page answers: {page}");
        return VectorSearchTests.Sources(page).Select(s => s[..^".txt".Length]).ToList();
    }

    private static string Moved(int shown) =>
        "the ranking moved since the page before, as pieces gained vectors or the reranker ran differently, though no document's "
        + $"text changed; this page goes on from the ranking as it is now, leaving out the {shown} pieces the pages before showed, so none shows twice";

    /// <summary>
    /// The first page is cut while no piece has a vector, by keyword alone: a, b. The vectors arrive, and the ranking
    /// turns round to f, e, d, c, b, a; the next pages go on from it without a and b: f, e, then d, c, and end there.
    /// </summary>
    [Fact]
    public async Task VectorsThatArriveBetweenPages_MoveTheRanking_AndTheNextPageGoesOnWithoutAPieceTwice()
    {
        using var gate = new SemaphoreSlim(0);
        using var tools = await LoadedAsync(new SearchWeights(1, 0, 2), new TopicEmbedder { Gate = gate });

        var first = await Page(tools, 2, null);
        Shown(first).Should().Equal("a", "b");
        gate.Release(10);
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(_bound);
        Shown(await Page(tools, 6, null)).Should().Equal(new[] { "f", "e", "d", "c", "b", "a" }, "with every vector stored the ranking turns round");

        var second = await Page(tools, 2, Next(first));
        Shown(second).Should().Equal("f", "e");
        second["data"]!["notes"]!.Values<string>().Should().Equal(Moved(2));
        second["meta"]!["totalCount"]!.Value<int>().Should().Be(6);
        var third = await Page(tools, 2, Next(second));
        Shown(third).Should().Equal("d", "c");
        third["data"]!["notes"].Should().BeNull("the ranking did not move again");
        Next(third).Should().BeNull("every piece of the ranking has been shown once");
    }

    /// <summary>
    /// The reranker reads the first page's pieces and turns them round, f first; for the next page it runs out of its
    /// time, so the merged order stands, a first. The next page leaves out what the first showed.
    /// </summary>
    [Fact]
    public async Task ARerankerThatRunsOutOfTimeOnTheNextPage_MovesTheRanking_AndTheNextPageGoesOnWithoutAPieceTwice()
    {
        using var held = new SemaphoreSlim(1);
        var clock = new ManualTimeProvider();
        using var tools = await LoadedAsync(new SearchWeights(1, 0, 0), new TopicEmbedder(), new FakeReranker { Gate = held }, clock);

        var first = await Page(tools, 3, null);
        Shown(first).Should().Equal("f", "e", "d");
        clock.Expire();
        var second = await Page(tools, 3, Next(first));

        Shown(second).Should().Equal("a", "b", "c");
        second["data"]!["notes"]!.Values<string>().Should().Equal(Moved(3));
        second["meta"]!["reasons"]!.Values<string>().Should().Contain(r => r.StartsWith("reranking ran out of its 1.5 seconds", StringComparison.Ordinal));
        Next(second).Should().BeNull();
    }

    /// <summary>A ranking that moved as a document's text changed is another list, so its cursor is still refused.</summary>
    [Fact]
    public async Task ARankingThatMovedAsTheTextChanged_RefusesTheCursor()
    {
        using var tools = await LoadedAsync(new SearchWeights(1, 0, 0), new TopicEmbedder());
        var first = await Page(tools, 2, null);
        var cursor = Next(first)!;

        _corpus.WriteSource("a.txt", "A note.\nNo longer about that animal.");
        var refused = await Page(tools, 2, cursor);

        refused["success"]!.Value<bool>().Should().BeFalse();
        refused["error"]!["message"]!.Value<string>().Should().Be(
            $"The corpus changed since the page cursor '{cursor}' came from; the next page would be of another list");
    }

    /// <summary>A cursor carries how many pieces it marks and a mark for each; one whose marks do not match its count is no cursor doclens issued.</summary>
    [Fact]
    public async Task ACursorWhoseMarksDoNotMatchItsCount_IsInvalid()
    {
        using var tools = await LoadedAsync(new SearchWeights(1, 0, 0), new TopicEmbedder());
        var cursor = Next(await Page(tools, 2, null))!;
        cursor.Should().MatchRegex("^2\\.[0-9a-f]{12}\\.[0-9a-f]{12}\\.[A-Za-z0-9_-]{14}$");

        var forged = "3" + cursor[1..];
        TestCorpus.ErrorOf(await tools.SearchAsync("quokka", 2, forged, CancellationToken.None), ErrorCodes.InvalidParameter)["message"]!
            .Value<string>().Should().Be($"Invalid cursor '{forged}'");
    }
}
