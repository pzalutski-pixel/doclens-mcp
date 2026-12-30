using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// Pieces as an agent meets them: search names a piece by its key, get resolves a piece key, a section
/// key (its pieces joined) and a heading that itself ends in @ and a number, map gives each heading's
/// lines and piece count, and a sync matches pieces by key and text, so an edit rewrites only the
/// pieces it changed. docs/long.md's lines are counted by hand: the heading on 1, the paragraphs on 3,
/// 5, 7, 9 and 11, the second heading on 13 and its text on 15.
/// </summary>
public sealed class PiecesThroughTheToolsTests : IDisposable
{
    private static readonly string[] _names = { "aardvark", "badger", "cheetah", "dingo", "eland" };

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>
    /// Paragraph <paramref name="n"/>, counted from 1: 559 to 563 characters, 140 or 141 tokens, so two and their
    /// blank line fit in one 400-token piece and three do not. Each names an animal no other does.
    /// </summary>
    private static string Paragraph(int n, string? word = null) =>
        string.Join(" ", Enumerable.Repeat($"Paragraph {n} carries words.", 20)) + $" It names the {word ?? _names[n - 1]}.";

    private static string Long(IReadOnlyList<string> paragraphs) =>
        "# Long\n\n" + string.Join("\n\n", paragraphs) + "\n\n## Tail\n\nTail text.\n";

    private static List<string> Paragraphs() => Enumerable.Range(1, 5).Select(n => Paragraph(n)).ToList();

    private async Task<TestTools> LoadedAsync(IReadOnlyList<string> paragraphs)
    {
        _corpus.WriteSource("docs/long.md", Long(paragraphs));
        return await _corpus.LoadedAsync();
    }

    private static async Task<JToken> Get(TestTools tools, string key) =>
        TestCorpus.Data(await tools.GetAsync(key, 200_000, CancellationToken.None));

    private static (int, int) LinesOf(JToken answer) => (answer["lines"]!["first"]!.Value<int>(), answer["lines"]!["last"]!.Value<int>());

    [Fact]
    public async Task Search_NamesThePieceThatHoldsTheWord_WithItsLines()
    {
        using var tools = await LoadedAsync(Paragraphs());

        var hit = TestCorpus.Data(await tools.SearchAsync("cheetah", null, null, CancellationToken.None))["passages"]!.Single();

        hit["key"]!.Value<string>().Should().Be("docs/long.md#Long@2", "the third paragraph opens the section's second piece");
        LinesOf(hit).Should().Be((7, 9));
    }

    [Fact]
    public async Task Get_APieceKey_IsThatPiece()
    {
        using var tools = await LoadedAsync(Paragraphs());
        var paragraphs = Paragraphs();

        var piece = await Get(tools, "docs/long.md#Long@2");

        piece["key"]!.Value<string>().Should().Be("docs/long.md#Long@2");
        piece["heading"]!.Value<string>().Should().Be("Long");
        piece["text"]!.Value<string>().Should().Be(paragraphs[2] + "\n\n" + paragraphs[3]);
        LinesOf(piece).Should().Be((7, 9));
        piece["date"]!.Value<string>().Should().NotBeNullOrEmpty();
        (await Get(tools, "docs/long.md#Tail@1"))["key"]!.Value<string>().Should().Be("docs/long.md#Long / Tail@1",
            "a trailing segment of the path names the piece as it names the section");
    }

    [Fact]
    public async Task Get_ASectionKey_IsItsPiecesJoined()
    {
        using var tools = await LoadedAsync(Paragraphs());

        var section = await Get(tools, "docs/long.md#Long");

        section["text"]!.Value<string>().Should().Be(string.Join("\n\n", Paragraphs()), "the section reads as the file does");
        LinesOf(section).Should().Be((1, 11));
        section["firstPiece"]!.Value<int>().Should().Be(1);
        section["pieces"]!.Value<int>().Should().Be(3);
        (await Get(tools, "docs/long.md"))["text"]!.Value<string>().Should().Be(
            "# Long\n\n" + string.Join("\n\n", Paragraphs()) + "\n\n## Tail\n\nTail text.");
    }

    [Fact]
    public async Task Get_APositionPastTheLastPiece_IsUnitNotFound()
    {
        using var tools = await LoadedAsync(Paragraphs());

        var error = TestCorpus.ErrorOf(await tools.GetAsync("docs/long.md#Long@9", null, CancellationToken.None), ErrorCodes.UnitNotFound);

        error["message"]!.Value<string>().Should().Be("No piece @9 under the heading 'Long' in docs/long.md");
        error["context"]!["headings"]!.Values<string>().Should().Equal("Long", "Long / Tail");
    }

    [Fact]
    public async Task Get_AHeadingThatEndsInAtAndANumber_IsStillItsSection()
    {
        _corpus.WriteSource("docs/release.md", "# Release @2\n\nShipped.\n");
        using var tools = await _corpus.LoadedAsync();

        var section = await Get(tools, "docs/release.md#Release @2");

        section["heading"]!.Value<string>().Should().Be("Release @2");
        section["text"]!.Value<string>().Should().Be("Shipped.");
        (await Get(tools, "docs/release.md#Release @2@1"))["text"]!.Value<string>().Should().Be("Shipped.");
    }

    [Fact]
    public async Task Map_GivesEachHeadingItsLinesAndPieceCount()
    {
        using var tools = await LoadedAsync(Paragraphs());

        var document = TestCorpus.Data(await tools.MapAsync(CancellationToken.None))["documents"]!
            .Single(d => d["source"]!.Value<string>() == "docs/long.md");

        document["headings"]!.Select(h => (h["heading"]!.Value<string>(), LinesOf(h), h["pieces"]!.Value<int>())).Should().Equal(
            ("Long", (1, 11), 3), ("Long / Tail", (13, 15), 1));
    }

    /// <summary>
    /// An edit inside one piece rewrites that piece alone; the pieces before and after it, and the other
    /// section, keep their units. Pieces a shorter text no longer has are removed, and a piece that moves
    /// up the file keeps its unit with its new lines.
    /// </summary>
    [Fact]
    public async Task ASync_RewritesOnlyThePiecesAnEditChanged()
    {
        var paragraphs = Paragraphs();
        using var tools = await LoadedAsync(paragraphs);
        var before = tools.Corpus.Units.LiveInSource("docs/long.md");
        before.Select(u => (u.HeadingPath, u.Position)).Should().Equal(("Long", 1), ("Long", 2), ("Long", 3), ("Long / Tail", 1));

        paragraphs[3] = Paragraph(4, "dromedary");
        _corpus.WriteSource("docs/long.md", Long(paragraphs));
        await tools.MapAsync(CancellationToken.None);

        var report = tools.LastSyncReport!;
        report.UnitsChanged.Should().Be(1, "only the piece that holds the fourth paragraph changed");
        report.UnitsAdded.Should().Be(0);
        report.UnitsRemoved.Should().Be(0);
        var edited = tools.Corpus.Units.LiveInSource("docs/long.md");
        edited.Select(u => u.Id).Should().Equal(before.Select(u => u.Id), "every piece is the unit it was");
        edited[1].Text.Should().Contain("dromedary");
        edited.Where(u => u.Position != 2 || u.HeadingPath != "Long").Select(u => u.Text)
            .Should().Equal(before.Where(u => u.Position != 2 || u.HeadingPath != "Long").Select(u => u.Text));

        paragraphs.RemoveAt(4);
        _corpus.WriteSource("docs/long.md", Long(paragraphs));
        await tools.MapAsync(CancellationToken.None);

        tools.LastSyncReport!.UnitsRemoved.Should().Be(1, "the fifth paragraph's piece is gone");
        var shorter = tools.Corpus.Units.LiveInSource("docs/long.md");
        shorter.Select(u => (u.HeadingPath, u.Position)).Should().Equal(("Long", 1), ("Long", 2), ("Long / Tail", 1));
        var tail = shorter.Single(u => u.HeadingPath == "Long / Tail");
        tail.Id.Should().Be(before[3].Id, "a piece whose text is unchanged keeps its unit");
        tail.Lines.Should().Be(new LineRange(13, 13), "two lines fewer above it");
        tools.Store.Scalar<int>("SELECT count(*) FROM units WHERE id = $id", ("$id", before[2].Id)).Should().Be(0, "a piece the document lost is deleted");
    }
}
