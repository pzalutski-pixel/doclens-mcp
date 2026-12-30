using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// The page a search answers with: the best pieces whole as passages, at most 8, then one-line pointers to the next
// ones, 20 pieces in all by default, within about 4,000 tokens. Passages that would take an answer past that are
// given as pointers, and a note says so; a cursor continues with the next passages and pointers.
public sealed class SearchPageTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static string Two(int n) => n.ToString("00", CultureInfo.InvariantCulture);

    /// <summary>Documents q01 to q<paramref name="count"/>, each one short piece of two sentences that holds "quokka".</summary>
    private void Quokkas(int count)
    {
        for (var n = 1; n <= count; n++)
            _corpus.WriteSource($"quokka/q{Two(n)}.md", $"# Quokka {Two(n)}\n\nThe quokka rule {Two(n)} holds. It is kept.\n");
    }

    private static string Key(int n) => $"quokka/q{Two(n)}.md#Quokka {Two(n)}@1";

    private static List<string> Keys(JToken list) => list.Select(e => e["key"]!.Value<string>()!).ToList();

    /// <summary>
    /// Twenty-five pieces match alike, so they rank by document. The first page holds the first 8 whole, each with its
    /// key, document, heading path, lines, date, score and text, and the next 12 as pointers, each with its key, heading
    /// path, lines and first sentence.
    /// </summary>
    [Fact]
    public async Task APage_IsEightPassagesWhole_ThenTwelvePointers_InRankingOrder()
    {
        Quokkas(25);
        using var tools = await _corpus.LoadedAsync();

        var envelope = await tools.SearchAsync("quokka", null, null, CancellationToken.None);
        var data = TestCorpus.Data(envelope);
        var meta = TestCorpus.Meta(envelope);

        Keys(data["passages"]!).Should().Equal(Enumerable.Range(1, 8).Select(Key));
        Keys(data["pointers"]!).Should().Equal(Enumerable.Range(9, 12).Select(Key));
        var passage = (JObject)data["passages"]![0]!;
        passage.Properties().Select(p => p.Name).Should().Equal("key", "source", "heading", "lines", "date", "score", "text");
        passage["source"]!.Value<string>().Should().Be("quokka/q01.md");
        passage["heading"]!.Value<string>().Should().Be("Quokka 01");
        (passage["lines"]!["first"]!.Value<int>(), passage["lines"]!["last"]!.Value<int>()).Should().Be((3, 3));
        passage["date"]!.Value<string>().Should().Be(
            Timestamps.Format(new DateTimeOffset(File.GetLastWriteTimeUtc(_corpus.SourcePath("quokka/q01.md")), TimeSpan.Zero)));
        passage["text"]!.Value<string>().Should().Be("The quokka rule 01 holds. It is kept.", "a passage is the piece verbatim");
        var pointer = (JObject)data["pointers"]![0]!;
        pointer.Properties().Select(p => p.Name).Should().Equal("key", "heading", "lines", "lead", "cut");
        pointer["heading"]!.Value<string>().Should().Be("Quokka 09");
        pointer["lead"]!.Value<string>().Should().Be("The quokka rule 09 holds.", "a pointer's lead is its piece's first sentence");
        pointer["cut"]!.Value<bool>().Should().BeFalse();
        data["notes"].Should().BeNull();
        meta["totalCount"]!.Value<int>().Should().Be(25);
        meta["returned"]!.Value<int>().Should().Be(20);
        meta["nextCursor"]!.Value<string>().Should().MatchRegex("^20\\.[0-9a-f]{12}\\.[0-9a-f]{12}\\.[A-Za-z0-9_-]{134}$");
    }

    /// <summary>The cursor continues with the next passages and pointers: page after page, every piece once, in ranking order.</summary>
    [Fact]
    public async Task ACursor_ContinuesWithTheNextPassagesAndPointers()
    {
        Quokkas(25);
        using var tools = await _corpus.LoadedAsync();

        var first = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 10, null, CancellationToken.None));
        var second = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 10, first["meta"]!["nextCursor"]!.Value<string>(), CancellationToken.None));
        var third = TestCorpus.ToJObject(await tools.SearchAsync("quokka", 10, second["meta"]!["nextCursor"]!.Value<string>(), CancellationToken.None));

        Keys(first["data"]!["passages"]!).Should().Equal(Enumerable.Range(1, 8).Select(Key));
        Keys(first["data"]!["pointers"]!).Should().Equal(Key(9), Key(10));
        Keys(second["data"]!["passages"]!).Should().Equal(Enumerable.Range(11, 8).Select(Key), "a next page opens with passages again");
        Keys(second["data"]!["pointers"]!).Should().Equal(Key(19), Key(20));
        Keys(third["data"]!["passages"]!).Should().Equal(Enumerable.Range(21, 5).Select(Key));
        third["data"]!["pointers"]!.Should().BeEmpty();
        third["meta"]!["nextCursor"]!.Type.Should().Be(JTokenType.Null);
    }

    /// <summary>
    /// Twenty pieces of about 1,590 characters each match. Eight whole would take the answer past 4,000 tokens, so the
    /// first 7 are passages and the 13 after them pointers, the page still holding 20, and a note says so. The answer,
    /// written as the wire writes it with its size stated, stays within 4,000 tokens.
    /// </summary>
    [Fact]
    public async Task PassagesThatWouldPassTheSize_AreGivenAsPointers_AndANoteSaysSo()
    {
        for (var n = 1; n <= 20; n++)
        {
            _corpus.WriteSource($"zebra/z{Two(n)}.md",
                $"# Zebra {Two(n)}\n\nThe zebra note {Two(n)} opens here. {string.Join(' ', Enumerable.Repeat("lorem", 260))}\n");
        }
        using var tools = await _corpus.LoadedAsync();

        var envelope = await tools.SearchAsync("zebra", null, null, CancellationToken.None);
        var data = TestCorpus.Data(envelope);

        data["passages"]!.Count().Should().Be(7);
        Keys(data["passages"]!).Should().Equal(Enumerable.Range(1, 7).Select(n => $"zebra/z{Two(n)}.md#Zebra {Two(n)}@1"));
        Keys(data["pointers"]!).Should().Equal(Enumerable.Range(8, 13).Select(n => $"zebra/z{Two(n)}.md#Zebra {Two(n)}@1"));
        data["passages"]![0]!["text"]!.Value<string>()!.Length.Should().BeGreaterThan(1_500, "each passage is its piece whole");
        data["notes"]!.Values<string>().Should().Equal(
            "1 of the first 8 pieces is a pointer rather than a passage, to keep this answer within about 4,000 tokens; get reads each by its key");
        TestCorpus.Meta(envelope)["returned"]!.Value<int>().Should().Be(20);
        var written = JsonSerializer.Serialize(envelope.Sized(4_000), Json.WireOptions);
        AnswerSize.TokensOf(written.Length).Should().BeLessThanOrEqualTo(SearchPage.MaxTokens);
    }

    /// <summary>
    /// Pointers too large to fit, as under headings six levels deep, end the page early with a note, and the cursor
    /// continues after the last one shown; the first piece is always shown, so a page always moves on.
    /// </summary>
    [Fact]
    public void APageWhosePointersDoNotFit_EndsEarly_AndAlwaysShowsItsFirstPiece()
    {
        var heading = string.Join(" / ", Enumerable.Repeat(new string('h', 200), 6));
        var entries = Enumerable.Range(1, 20)
            .Select(n => new PageEntry($"deep.md#{heading}@{n}", "deep.md", heading, null, null, new LineRange(n, n), null, 0.01, $"Piece {n}."))
            .ToList();

        var cut = SearchPage.Cut(entries, SearchPage.Room("deep", Array.Empty<string>(), SearchCursor.MostCharacters(20)));

        cut.Passages.Should().BeEmpty("no passage fits beside the pointers after it");
        cut.Pointers.Should().HaveCountGreaterThan(1).And.HaveCountLessThan(20);
        cut.Notes.Should().Equal(
            "8 of the first 8 pieces are pointers rather than passages, to keep this answer within about 4,000 tokens; get reads each by its key",
            $"this page ends after {cut.Pointers.Count} of its 20 pieces, to keep this answer within about 4,000 tokens; nextCursor goes on from there");

        var alone = SearchPage.Cut(entries.Take(1).ToList(), 10);
        alone.Pointers.Select(p => p.Key).Should().Equal(entries[0].Key);
        alone.Passages.Should().BeEmpty();
    }

    /// <summary>A pointer's lead is its piece's first sentence on one line, or, past 120 characters, its start, cut at a word.</summary>
    [Theory]
    [InlineData("First words. Second words.", "First words.", false)]
    [InlineData("A sentence that wraps\nacross  two lines. Then more.", "A sentence that wraps across two lines.", false)]
    [InlineData("No mark ends this text", "No mark ends this text", false)]
    [InlineData("", "", false)]
    public void APointersLead_IsTheFirstSentence(string text, string lead, bool cut)
    {
        SearchPage.Lead(text).Should().Be((lead, cut));
    }

    [Fact]
    public void APointersLead_OfALongSentence_IsItsStart_CutAtAWord()
    {
        var sentence = string.Join(' ', Enumerable.Repeat("seventeen", 20)) + ".";

        var (lead, cut) = SearchPage.Lead(sentence + " Next.");

        cut.Should().BeTrue();
        lead.Should().Be(string.Join(' ', Enumerable.Repeat("seventeen", 12)), "twelve words are 119 characters, and a thirteenth would pass 120");
        SearchPage.Lead(new string('x', 300)).Should().Be((new string('x', 120), true), "a sentence with no space is cut at 120");
    }
}
