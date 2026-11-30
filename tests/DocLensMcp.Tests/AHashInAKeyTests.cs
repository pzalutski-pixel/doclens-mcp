using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A # may stand in a folder's name, in a file's name and in a heading, and in all of them at once. Every key search
/// and map hand out names in get what it named, and so do a document's path alone and its lines, however many # the
/// key holds: only the documents the corpus holds say where its source id ends.
/// </summary>
public sealed class AHashInAKeyTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private async Task<TestTools> LoadedAsync()
    {
        _corpus.WriteSource("C#/async.md", "# Async\n\nConfigureAwait in libraries avoids the captured context.\n");
        _corpus.WriteSource("issue #12.md", "# Crash\n\nThe crash in issue twelve came from a null handle.\n");
        _corpus.WriteSource("notes.md", "# C# notes\n\nPattern matching on records reads well.\n\n## Span #2\n\nStackalloc pairs with a span.\n");
        _corpus.WriteSource("C#/issue #7.md", "# C# notes\n\nThe nullable warnings rose after the upgrade.\n");
        return await _corpus.LoadedAsync();
    }

    private static async Task<JToken> Get(TestTools tools, string key)
    {
        var answer = TestCorpus.ToJObject(await tools.GetAsync(key, null, CancellationToken.None));
        answer["success"]!.Value<bool>().Should().BeTrue($"get must resolve '{key}': {answer}");
        return answer["data"]!;
    }

    /// <summary>Each passage a search answers with is read back by its key as the same piece of the same document.</summary>
    [Theory]
    [InlineData("ConfigureAwait libraries", "C#/async.md", "C#/async.md#Async@1")]
    [InlineData("crash issue twelve", "issue #12.md", "issue #12.md#Crash@1")]
    [InlineData("pattern matching records", "notes.md", "notes.md#C# notes@1")]
    [InlineData("stackalloc", "notes.md", "notes.md#C# notes / Span #2@1")]
    [InlineData("nullable warnings upgrade", "C#/issue #7.md", "C#/issue #7.md#C# notes@1")]
    public async Task EveryKeyASearchHandsOut_ResolvesInGet(string query, string source, string key)
    {
        using var tools = await LoadedAsync();
        var passage = TestCorpus.Data(await tools.SearchAsync(query, null, null, CancellationToken.None))["passages"]![0]!;
        passage["key"]!.Value<string>().Should().Be(key);
        passage["source"]!.Value<string>().Should().Be(source);

        var piece = await Get(tools, key);
        (piece["source"]!.Value<string>(), piece["key"]!.Value<string>()).Should().Be((source, key));
        piece["text"]!.Value<string>().Should().Be(passage["text"]!.Value<string>());
    }

    /// <summary>Each document map lists, each of its sections, and the lines of its file are read by the source and heading map gives.</summary>
    [Fact]
    public async Task EverySourceAndHeadingMapHandsOut_ResolvesInGet_AndSoDoItsLines()
    {
        using var tools = await LoadedAsync();
        var documents = TestCorpus.Data(await tools.MapAsync(CancellationToken.None))["documents"]!
            .Where(d => d["source"]!.Value<string>()!.Contains('#') || d["source"]!.Value<string>() == "notes.md").ToList();
        documents.Select(d => d["source"]!.Value<string>()).Should().Equal("C#/async.md", "C#/issue #7.md", "issue #12.md", "notes.md");

        foreach (var document in documents)
        {
            var source = document["source"]!.Value<string>()!;
            (await Get(tools, source))["source"]!.Value<string>().Should().Be(source);
            foreach (var heading in document["headings"]!.Select(h => h["heading"]!.Value<string>()!))
            {
                var section = await Get(tools, source + "#" + heading);
                (section["source"]!.Value<string>(), section["heading"]!.Value<string>()).Should().Be((source, heading));
            }
            var lines = await Get(tools, source + ":1-1");
            (lines["source"]!.Value<string>(), lines["text"]!.Value<string>()).Should().Be((source, "# " + document["title"]!.Value<string>()));
        }
        (await Get(tools, "C#/issue #7.md:3"))["text"]!.Value<string>().Should().Be("The nullable warnings rose after the upgrade.");
    }

    /// <summary>A key whose document the corpus does not hold is a missing source, whichever # it might have been cut at.</summary>
    [Fact]
    public async Task AKeyOfNoDocument_IsSourceNotFound()
    {
        using var tools = await LoadedAsync();
        TestCorpus.ErrorOf(await tools.GetAsync("C#/missing.md#Async@1", null, CancellationToken.None), ErrorCodes.SourceNotFound);
        TestCorpus.ErrorOf(await tools.GetAsync("C#/async.md#Nowhere", null, CancellationToken.None), ErrorCodes.UnitNotFound);
    }
}
