using FluentAssertions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// What an answer says about a document is the same wherever it speaks of one, in map, in a search's passages and in
/// every form of get: the status and the date its front matter states, as written, and the day its file was last saved,
/// which is never given as the document's date. What the document does not state is left out.
/// </summary>
public sealed class DocumentFactsTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>The facts among an answer's fields, in their order, as JSON.</summary>
    private static string Facts(JToken holder) => new JObject(((JObject)holder).Properties()
        .Where(p => p.Name is "status" or "date" or "modified")).ToString(Formatting.None);

    private async Task<TestTools> LoadedAsync(string document)
    {
        _corpus.WriteSource("docs/quokka.md", document);
        File.SetLastWriteTimeUtc(_corpus.SourcePath("docs/quokka.md"), new DateTime(2026, 10, 31, 23, 59, 0, DateTimeKind.Utc));
        return await _corpus.LoadedAsync();
    }

    private static async Task<JToken> Mapped(TestTools tools, string detail) =>
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None, detail: detail))["documents"]!
            .Single(d => d["source"]!.Value<string>() == "docs/quokka.md");

    private static async Task<JToken> Passage(TestTools tools) =>
        TestCorpus.Data(await tools.SearchAsync("quokka", null, null, CancellationToken.None))["passages"]!.Single();

    [Theory]
    [InlineData("---\nstatus: superseded\ndate: 2024-01-15\nowner: hr\n---\n", "{\"status\":\"superseded\",\"date\":\"2024-01-15\",\"modified\":\"2026-10-31\"}")]
    [InlineData("---\nDate: \"spring 2024, second draft\"\nowner: hr\n---\n", "{\"date\":\"spring 2024, second draft\",\"modified\":\"2026-10-31\"}")]
    [InlineData("---\ndate: 2001-12-14t21:59:43.10-05:00\nowner: hr\n---\n", "{\"date\":\"2001-12-14t21:59:43.10-05:00\",\"modified\":\"2026-10-31\"}")]
    [InlineData("+++\ndate = 2024-01-15\nowner = \"hr\"\n+++\n", "{\"date\":\"2024-01-15\",\"modified\":\"2026-10-31\"}")]
    [InlineData("---\nstatus: ~\ndate: null\nowner: hr\n---\n", "{\"modified\":\"2026-10-31\"}")]
    [InlineData("---\ndate: [2024, 2025]\nowner: hr\n---\n", "{\"date\":\"2024, 2025\",\"modified\":\"2026-10-31\"}")]
    [InlineData("---\ndate: {from: 2024, to: 2025}\nowner: hr\n---\n", "{\"modified\":\"2026-10-31\"}")]
    public async Task EveryAnswer_GivesTheStatusAndDateTheDocumentStates_AsWritten_AndTheDayItsFileWasSaved(string front, string facts)
    {
        using var tools = await LoadedAsync(front + "# Rule\n\nThe quokka sleeps at noon.\n");

        var document = TestCorpus.Data(await tools.GetAsync("docs/quokka.md", null, CancellationToken.None));
        Facts(document).Should().Be(facts);
        document["metadata"]!.ToString(Formatting.None).Should().Be("{\"owner\":\"hr\"}", "the metadata is the other fields");
        Facts(await Mapped(tools, "headings")).Should().Be(facts);
        Facts(await Mapped(tools, "documents")).Should().Be(facts);
        Facts(await Passage(tools)).Should().Be(facts);
        foreach (var key in new[] { "docs/quokka.md#Rule", "docs/quokka.md#Rule@1", "docs/quokka.md:1-2" })
            Facts(TestCorpus.Data(await tools.GetAsync(key, null, CancellationToken.None))).Should().Be(facts, key);
    }

    /// <summary>With synchronizing left to load_corpus, get still reads lines from the file as it is, so the day given with them is that file's.</summary>
    [Fact]
    public async Task LinesReadFromAFileSavedSinceTheLoad_GiveTheDayOfThatSave()
    {
        using var manual = TestCorpus.Copy(sync: SyncMode.Manual);
        manual.WriteSource("docs/quokka.md", "# Rule\n\nThe quokka sleeps at noon.\n");
        using var tools = await manual.LoadedAsync();

        manual.WriteSource("docs/quokka.md", "# Rule\n\nThe quokka sleeps at dusk.\n");
        File.SetLastWriteTimeUtc(manual.SourcePath("docs/quokka.md"), new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc));

        var lines = TestCorpus.Data(await tools.GetAsync("docs/quokka.md:3", null, CancellationToken.None));
        (lines["text"]!.Value<string>(), lines["modified"]!.Value<string>()).Should().Be(("The quokka sleeps at dusk.", "2026-11-02"));
        TestCorpus.Data(await tools.GetAsync("docs/quokka.md", null, CancellationToken.None))["modified"]!.Value<string>()
            .Should().Be("2026-09-18", "the indexed document is the one the load read");
    }
}
