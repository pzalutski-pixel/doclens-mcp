using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A search's cursor carries a digest of the ranking its page was cut from and one of the corpus's
/// text. When a document's text changes and the ranking with it, search refuses the next page and says
/// why, so a client never reads a second page of another list. A change that leaves the ranking as it
/// was, such as an edit to an unrelated document, keeps the cursor valid; a ranking that moves while
/// the text does not is ARankingThatMovesTests'.
/// </summary>
public sealed class APageKnowsWhenTheCorpusMovedTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static string Document(int n) => $"# R{n}\n\nThe quokka retention rule {n} holds.\n";

    private async Task<TestTools> LoadedAsync()
    {
        for (var n = 1; n <= 4; n++)
            _corpus.WriteSource($"r{n}.md", Document(n));
        var tools = _corpus.NewTools();
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        return tools;
    }

    private static void StaleCursorRefused(JObject answer, string cursor)
    {
        answer["success"]!.Value<bool>().Should().BeFalse($"a page of another list is no second page: {answer}");
        answer["error"]!["code"]!.Value<string>().Should().Be("INVALID_PARAMETER");
        answer["error"]!["message"]!.Value<string>().Should().Be(
            $"The corpus changed since the page cursor '{cursor}' came from; the next page would be of another list");
        answer["error"]!["hint"]!.Value<string>().Should().Be("Start again from the first page: call without a cursor.");
    }

    private static IEnumerable<string> RankedKeys(JObject answer) =>
        answer["data"]!["passages"]!.Concat(answer["data"]!["pointers"]!).Select(u => u["key"]!.Value<string>()!);

    /// <summary>A matching document added after the first page changes the ranking that page was cut from, so its cursor is refused.</summary>
    [Fact]
    public async Task Search_RefusesACursor_WhenTheRankingChanged()
    {
        using var tools = await LoadedAsync();
        var first = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, null, CancellationToken.None));
        var cursor = first["meta"]!["nextCursor"]!.Value<string>()!;

        _corpus.WriteSource("r5.md", Document(5));
        StaleCursorRefused(TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, cursor, CancellationToken.None)), cursor);
    }

    /// <summary>
    /// A corpus loaded in place of the one a cursor came from ranks other pieces, though its index numbers them as the first
    /// numbered its own, so the cursor is refused.
    /// </summary>
    [Fact]
    public async Task Search_RefusesACursorOfAnotherCorpus()
    {
        using var other = TestCorpus.Copy();
        for (var n = 1; n <= 4; n++)
            other.WriteSource($"s{n}.md", Document(n));
        using var tools = await LoadedAsync();
        var first = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, null, CancellationToken.None));
        var cursor = first["meta"]!["nextCursor"]!.Value<string>()!;

        TestCorpus.Data(await tools.LoadCorpusAsync(other.Root, null, CancellationToken.None));
        StaleCursorRefused(TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, cursor, CancellationToken.None)), cursor);
    }

    /// <summary>A bare offset is not a cursor doclens issued, so it is refused as an invalid cursor.</summary>
    [Fact]
    public async Task ABareOffset_IsNotACursor()
    {
        using var tools = await LoadedAsync();
        var answer = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, "2", CancellationToken.None));
        answer["error"]!["message"]!.Value<string>().Should().Be("Invalid cursor '2'");
    }

    /// <summary>An edit to a document the search does not find leaves its ranking as it was, so its next page answers.</summary>
    [Fact]
    public async Task Search_AnswersTheNextPage_WhenAnUnrelatedDocumentChanged()
    {
        _corpus.WriteSource("other.md", "# Other\n\nUnrelated.\n");
        using var tools = await LoadedAsync();
        var first = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, null, CancellationToken.None));

        _corpus.WriteSource("other.md", "# Other\n\nUnrelated, edited.\n");
        var second = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 2, first["meta"]!["nextCursor"]!.Value<string>(),
            CancellationToken.None));

        second["success"]!.Value<bool>().Should().BeTrue($"the ranking did not move: {second}");
        RankedKeys(first).Concat(RankedKeys(second)).Should().BeEquivalentTo(Enumerable.Range(1, 4).Select(n => $"r{n}.md#R{n}@1"));
        second["meta"]!["nextCursor"]!.Type.Should().Be(JTokenType.Null);
    }

    /// <summary>
    /// A search's pages are pages of one ranking: 150 sections match and the ranking holds the first
    /// 100; read 30 at a time, every page states that one total and no section shows twice. The
    /// ranking's depth must not depend on the offset, or a later page is cut from a longer list than the first.
    /// The cursor marks every piece shown, and each answer stays within its size with it.
    /// </summary>
    [Fact]
    public async Task EveryPageOfASearch_IsAPageOfOneRanking()
    {
        _corpus.WriteSource("archive.md", string.Concat(Enumerable.Range(0, 150).Select(i => $"# Rule {i}\n\nWombat archive rule {i} holds.\n\n")));
        using var tools = await _corpus.LoadedAsync();
        var seen = new List<string>();
        var totals = new List<int>();
        var sizes = new List<int>();
        string? cursor = null;
        do
        {
            var answer = await tools.SearchAsync("wombat archive rule", 30, cursor, CancellationToken.None);
            var page = TestCorpus.ToJObject(answer);
            seen.AddRange(RankedKeys(page));
            totals.Add(page["meta"]!["totalCount"]!.Value<int>());
            sizes.Add(AnswerSize.TokensOf(JsonSerializer.Serialize(answer.Sized(4_000), Json.WireOptions).Length));
            cursor = page["meta"]!["nextCursor"]!.Type == JTokenType.Null ? null : page["meta"]!["nextCursor"]!.Value<string>();
        } while (cursor != null);

        totals.Should().AllBeEquivalentTo(100, "every page is a page of the ranking the first was cut from");
        seen.Should().HaveCount(100).And.OnlyHaveUniqueItems();
        sizes.Should().OnlyContain(tokens => tokens <= SearchPage.MaxTokens, "a cursor that marks more pieces leaves less room for them");
    }
}
