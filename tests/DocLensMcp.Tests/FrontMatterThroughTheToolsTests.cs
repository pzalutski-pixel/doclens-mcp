using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A document's front matter as an agent meets it: every word of the block is found by search, in a piece that is the
/// block as written, at the lines it stands on, and get gives it with the document. The title it states is found in the
/// document's other text, so a block that only restates it takes no place on a page from the text that answers.
/// </summary>
public sealed class FrontMatterThroughTheToolsTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private const string Yaml = """
        ---
        # kept by the wombat office
        title: Broker
        status: accepted
        deciders: [Marguerite, Oyelaran]
        tags:
          - gdpr
          - messaging
        contact: {name: Thessaly, room: 12b}
        description: >-
          We chose RabbitMQ
          because it is boring.

        base: &b quollish
        again: *b
        ---

        # Broker

        The queue is described here.
        """;

    private const string Toml = """
        +++
        title = "Broker" # kept by the wombat office
        status = "accepted"
        deciders = ["Marguerite", "Oyelaran"]
        tags = [
          "gdpr",
          "messaging",
        ]
        description = '''
        We chose RabbitMQ
        because it is boring.'''

        [contact]
        name = "Thessaly"
        kind = "quollish"
        +++

        # Broker

        The queue is described here.
        """;

    private static async Task<JToken> Search(TestTools tools, string query) =>
        TestCorpus.Data(await tools.SearchAsync(query, null, null, CancellationToken.None));

    private static async Task<List<string?>> Found(TestTools tools, string query)
    {
        var page = await Search(tools, query);
        return page["passages"]!.Concat(page["pointers"]!).Select(p => p["key"]!.Value<string>()).ToList();
    }

    [Theory]
    [InlineData(Yaml, 16)]
    [InlineData(Toml, 16)]
    public async Task EveryWordOfTheBlock_IsFound_InTheBlockAsWritten_AtItsLines(string text, int last)
    {
        _corpus.WriteSource("docs/adr.md", text);
        using var tools = await _corpus.LoadedAsync();
        var block = string.Join('\n', text.Split('\n')[..last]);

        foreach (var word in new[] { "wombat", "accepted", "Marguerite", "Oyelaran", "gdpr", "messaging", "Thessaly", "RabbitMQ", "boring", "quollish" })
        {
            var passage = (await Search(tools, word))["passages"]!.First();
            passage["key"]!.Value<string>().Should().Be("docs/adr.md#@1", $"only the front matter holds {word}");
            passage["text"]!.Value<string>().Should().Be(block);
            (passage["lines"]!["first"]!.Value<int>(), passage["lines"]!["last"]!.Value<int>()).Should().Be((1, last));
        }

        var whole = TestCorpus.Data(await tools.GetAsync("docs/adr.md", null, CancellationToken.None));
        whole["text"]!.Value<string>().Should().Be(text, "the document is given whole, its front matter with it");
        whole["metadata"]!["deciders"]!.Value<string>().Should().Be("Marguerite, Oyelaran");
        whole["metadata"]!["tags"]!.Value<string>().Should().Be("gdpr, messaging");
    }

    /// <summary>The title is in the block's text too, but the pieces of the document's other text are what it finds.</summary>
    [Theory]
    [InlineData("---\ntitle: Quokka naps\n---\n")]
    [InlineData("---\nstatus: accepted\ntitle: Quokka naps # draft\ndate: 2026-01-02\n---\n")]
    [InlineData("---\ntitle: >-\n  Quokka\n  naps\nstatus: accepted\n---\n")]
    [InlineData("---\nstatus: accepted\n---\n# Quokka naps\n")]
    [InlineData("+++\nstatus = \"accepted\"\ntitle = \"Quokka naps\"\n+++\n")]
    public async Task TheTitleTheBlockRestates_FindsTheTextUnderIt_AndNotTheBlock(string front)
    {
        _corpus.WriteSource("docs/quokka.md", front + "\n## Rules\n\nThey sleep at noon.\n");
        var embedder = new FakeEmbedder();
        using var tools = FakeEmbedder.Tools(_corpus.Config with { Search = SearchWeights.Default with { Vector = 0 } }, embedder);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None);

        (await Found(tools, "quokka naps")).Should().ContainSingle().Which.Should().EndWith("Rules@1");
        embedder.Texts.Where(t => t.Contains("Quokka", StringComparison.Ordinal)).Should().ContainSingle("by meaning too it is found in that text alone")
            .Which.Should().EndWith("They sleep at noon.");
        embedder.Texts.Any(t => t.Contains("accepted", StringComparison.Ordinal)).Should().Be(front.Contains("accepted", StringComparison.Ordinal));
        embedder.Texts.Should().OnlyContain(t => t.Any(char.IsLetterOrDigit), "a block that states nothing else has nothing to embed");

        var piece = TestCorpus.Data(await tools.GetAsync("docs/quokka.md#@1", null, CancellationToken.None));
        piece["text"]!.Value<string>().Should().Be(front[..(front.LastIndexOf(front[..3], StringComparison.Ordinal) + 3)]);
    }

    /// <summary>
    /// A front matter with no text beside it is what its title finds; once the document has text, the title finds that, and
    /// the front matter, whose own text did not change, no longer.
    /// </summary>
    [Fact]
    public async Task AFrontMatterAlone_IsFoundByItsTitle_UntilTheDocumentHasText()
    {
        const string front = "---\ntitle: Quokka naps\nowner: ops\n---\n";
        _corpus.WriteSource("docs/quokka.md", front);
        using var tools = await _corpus.LoadedAsync();
        (await Found(tools, "quokka naps")).Should().Equal("docs/quokka.md#@1");

        _corpus.WriteSource("docs/quokka.md", front + "\n# Rules\n\nThey sleep at noon.\n");
        (await Found(tools, "quokka naps")).Should().Equal("docs/quokka.md#Rules@1");
        (await Found(tools, "ops")).Should().Equal("docs/quokka.md#@1");

        _corpus.WriteSource("docs/quokka.md", front + "\n# Rules\n");
        (await Found(tools, "quokka naps")).Should().Equal(new[] { "docs/quokka.md#@1" }, "a heading with nothing under it is no text");
    }

    /// <summary>A title longer than an answer quotes is the document's only in part, so the block is found by the rest of it.</summary>
    [Fact]
    public async Task ATitleTooLongToQuote_IsFoundWhole()
    {
        _corpus.WriteSource("docs/quokka.md", "---\ntitle: " + string.Concat(Enumerable.Repeat("very ", 50)) + "bandicoot\n---\n# Rules\n\nThey sleep at noon.\n");
        using var tools = await _corpus.LoadedAsync();

        (await Found(tools, "bandicoot")).Should().Equal("docs/quokka.md#@1");
    }

    /// <summary>A front matter longer than a piece is cut between its lines, and each field is found in the piece that holds it, at its line.</summary>
    [Fact]
    public async Task ALongFrontMatter_IsCutAtItsLines_AndJoinedWithNothing()
    {
        var fields = Enumerable.Range(1, 200).Select(n => $"  - keyword{n} of the long list").ToList();
        _corpus.WriteSource("docs/long.md", "---\ntitle: Long\nkeywords:\n" + string.Join('\n', fields) + "\nstatus: accepted\n---\nShort text.\n");
        using var tools = await _corpus.LoadedAsync();

        var pieces = tools.Corpus.Units.InSource("docs/long.md");
        pieces.Should().HaveCountGreaterThan(3).And.OnlyContain(p => p.HeadingPath == "");
        pieces[^1].Text.Should().Be("Short text.");
        pieces[0].Text.Should().StartWith("---\ntitle: Long\n");
        pieces[^2].Text.Should().EndWith("\nstatus: accepted\n---");
        foreach (var n in new[] { 1, 100, 200 })
        {
            var passage = (await Search(tools, $"keyword{n}"))["passages"]!.Single();
            var line = n + 3;
            passage["text"]!.Value<string>()!.Split('\n')[line - passage["lines"]!["first"]!.Value<int>()].Should().Be(fields[n - 1]);
        }
    }
}
