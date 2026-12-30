using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A long table as an agent meets it: a passage and a piece that start inside it give the table's header row beside their
/// text, which is the file's own; the section they lie in reads as the file does; a question that names a column finds the
/// rows of every piece of the table; and the header is part of what a piece is embedded from.
/// </summary>
public sealed class TablesThroughTheToolsTests : IDisposable
{
    private const string Header = "| Plan | Requests | Storage |";

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>A document of one table of 200 rows under a sentence; row n is on line n + 6.</summary>
    private static string Plans(string header = Header) => "# Plans\n\nWhat each plan allows.\n\n" + header + "\n|---|---|---|\n"
        + string.Join('\n', Enumerable.Range(1, 200).Select(n => $"| plan{n} | {n * 100} | {n} GB |")) + "\n";

    private static async Task<JToken> Get(TestTools tools, string key) =>
        TestCorpus.Data(await tools.GetAsync(key, 200_000, CancellationToken.None));

    private static async Task<JToken> Search(TestTools tools, string query) =>
        TestCorpus.Data(await tools.SearchAsync(query, null, null, CancellationToken.None));

    [Fact]
    public async Task APassageAndAPiece_GiveTheHeaderOfTheTableTheyStartIn_AndTheTextAsWritten()
    {
        _corpus.WriteSource("docs/limits.md", Plans());
        using var tools = await _corpus.LoadedAsync();
        var file = Plans().Split('\n');

        var passage = (await Search(tools, "plan190"))["passages"]!.First();

        passage["tableHeader"]!.Value<string>().Should().Be(Header);
        var (first, last) = (passage["lines"]!["first"]!.Value<int>(), passage["lines"]!["last"]!.Value<int>());
        passage["text"]!.Value<string>().Should().Be(string.Join('\n', file[(first - 1)..last]), "the text is those lines of the file and nothing else");
        var piece = await Get(tools, passage["key"]!.Value<string>()!);
        piece["tableHeader"]!.Value<string>().Should().Be(Header);
        piece["text"]!.Value<string>().Should().Be(passage["text"]!.Value<string>());
        var start = await Get(tools, "docs/limits.md#Plans@2");
        start["text"]!.Value<string>().Should().StartWith(Header);
        start["tableHeader"].Should().BeNull("the piece the table starts in holds the header row itself, and the field is left out");

        var section = await Get(tools, "docs/limits.md#Plans");
        section["text"]!.Value<string>().Should().Be(string.Join('\n', file[2..^1]), "a section is the file's text, the header row in it once");
        section["tableHeader"].Should().BeNull();
    }

    /// <summary>Only the piece the table starts in holds the word "Storage" in its text, so without the header no question naming the column finds the row asked for.</summary>
    [Fact]
    public async Task AQuestionThatNamesAColumn_FindsTheRowInALaterPiece()
    {
        _corpus.WriteSource("docs/limits.md", Plans());
        using var tools = await _corpus.LoadedAsync();

        var found = (await Search(tools, "storage"))["passages"]!.Concat((await Search(tools, "storage"))["pointers"]!)
            .Select(p => p["key"]!.Value<string>()).Distinct().ToList();

        var pieces = tools.Corpus.Units.InSource("docs/limits.md");
        found.Should().BeEquivalentTo(pieces.Skip(1).Select(u => $"docs/limits.md#Plans@{u.Position}"), "every piece of the table is found by its columns' names");
        (await Search(tools, "storage plan190"))["passages"]!.First()["text"]!.Value<string>().Should().Contain("| plan190 |");
    }

    /// <summary>
    /// A column renamed changes no later piece's text, yet each is found and embedded by the new name after the next sync and
    /// no longer by the old one.
    /// </summary>
    [Fact]
    public async Task ARenamedColumn_ReachesEveryPieceOfTheTable()
    {
        _corpus.WriteSource("docs/limits.md", Plans());
        var embedder = new FakeEmbedder();
        using var tools = FakeEmbedder.Tools(_corpus.Config, embedder);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None);
        var before = tools.Corpus.Units.InSource("docs/limits.md");
        embedder.Texts.Should().Contain($"Plans\nPlans\n{Header}\n{before[^1].Text}", "the header stands above the text a later piece is embedded from");

        // As long as the name it takes the place of, so every row stays in the piece it was in.
        const string Renamed = "| Plan | Requests | Backups |";
        _corpus.WriteSource("docs/limits.md", Plans(Renamed));
        (await tools.MapAsync(CancellationToken.None)).Should().NotBeNull();
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None);

        var after = tools.Corpus.Units.InSource("docs/limits.md");
        after.Select(u => (u.Id, u.TableHeader)).Should().Equal(before.Select(u => (u.Id, u.TableHeader == null ? null : Renamed)), "each piece is the unit it was");
        after.Skip(2).Select(u => u.Text).Should().Equal(before.Skip(2).Select(u => u.Text), "no row changed");
        embedder.Texts.Should().Contain($"Plans\nPlans\n{Renamed}\n{after[^1].Text}");
        Holding("storage").Should().BeEmpty();
        Holding("backups").Should().BeEquivalentTo(after.Skip(1).Select(u => u.Id));

        IEnumerable<long> Holding(string word) => tools.Corpus.Units.KeywordSearch($"\"{word}\"", Scope.Corpus, 100, (1, 1, 1))
            .Where(h => h.SourceId == "docs/limits.md").Select(h => h.Id);
    }
}
