using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Identifiers are bounded where they enter, never cut on the wire: a heading cut to 200 characters
// and an ellipsis would name no section when passed back to get. A heading over 200 characters is
// read as text with a warning on the document, a heading path deeper than 20 levels is cut at the
// input, a source id over 1,024 characters is left out of the listing, and a field an answer marks
// as an identifier is written whole.
public sealed class IdentifierBoundsTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private static readonly string _longest = new('n', 200);
    private static readonly string _tooLong = new('n', 201);

    private async Task<TestTools> LoadAsync()
    {
        var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        return tools;
    }

    [Fact]
    public void AMarkdownHeadingLongerThanAnIdentifier_IsText_AndAWarning()
    {
        var document = new MarkdownFormat().Parse($"# Guide\n\nIntro.\n\n## {_tooLong}\n\nUnder it.\n\n## {_longest}\n\nKept.\n");

        document.Sections.Select(s => s.HeadingPath).Should().Equal("Guide", "Guide / " + _longest);
        document.Sections[0].Text.Should().Be($"Intro.\n\n## {_tooLong}\n\nUnder it.");
        document.Warnings.Should().Equal("the heading on line 5 is 201 characters long; a heading may be at most 200, so it is read as text");
    }

    [Fact]
    public void ASetextHeadingLongerThanAnIdentifier_IsText_AndAWarning()
    {
        var document = new MarkdownFormat().Parse($"# Guide\n\n{new string('s', 150)}\n{new string('s', 60)}\n---\n\nBody.\n");

        document.Sections.Select(s => s.HeadingPath).Should().Equal("Guide");
        document.Warnings.Should().Equal("the heading on line 3 is 211 characters long; a heading may be at most 200, so it is read as text");
    }

    [Fact]
    public void AnHtmlHeadingLongerThanAnIdentifier_IsText_AndAWarning()
    {
        var document = new HtmlFormat().Parse($"<h1>Guide</h1><p>Intro.</p><h2>{_tooLong}</h2><p>Under it.</p>");

        document.Sections.Select(s => s.HeadingPath).Should().Equal("Guide");
        document.Sections[0].Text.Should().Be($"Intro.\n\n{_tooLong}\n\nUnder it.");
        document.Warnings.Should().Equal("a heading is 201 characters long; a heading may be at most 200, so it is read as text");
    }

    /// <summary>A document is untrusted input, so the warnings name the first five headings read as text and count the rest.</summary>
    [Fact]
    public void HeadingsReadAsText_AreNamedFive_AndTheRestCounted()
    {
        var document = new MarkdownFormat().Parse(string.Concat(Enumerable.Range(0, 7).Select(i => $"## {_tooLong}\n\nBody {i}.\n\n")));

        document.Warnings.Should().HaveCount(6);
        document.Warnings[^1].Should().Be("2 more headings are longer than 200 characters and are read as text");
    }

    /// <summary>No format nests headings more than six deep, yet the path any format builds is still cut at twenty levels.</summary>
    [Fact]
    public void AHeadingPathDeeperThanTwentyLevels_IsCutAtTheInput_WithAWarning()
    {
        var warnings = new List<string>();
        var segments = Enumerable.Range(1, 23).Select(i => $"h{i}").ToList();

        var path = Section.PathOf(segments, warnings);

        path.Should().Be(string.Join(" / ", segments.Take(20)));
        warnings.Should().Equal("a heading path is 23 levels deep; it is cut at 20");
        Section.PathOf(segments.Take(20).ToList(), warnings).Should().Be(string.Join(" / ", segments.Take(20)));
        warnings.Should().HaveCount(1);
    }

    /// <summary>
    /// A field an answer marks as an identifier is written whole, because it is what get takes back:
    /// a heading is not cut at 200 characters, nor a source key over a deep heading path at 2,000.
    /// </summary>
    [Fact]
    public void AnIdentifier_IsNeverCutOnTheWire()
    {
        var heading = string.Join(" / ", Enumerable.Repeat(new string('h', 200), 12));
        var key = "docs/a.md#" + heading + "@1";
        var passage = new SearchPassage(key, null, null, new LineRange(3, 4), new DocumentFacts(null, null, "2026-01-01"), new[] { "words" }, "A passage.");
        var pointer = new SearchPointer(key, null, new LineRange(3, 4), "A passage.", false);
        var section = new MapHeading(heading, new LineRange(1, 4), 1, null);
        var document = new MapDocument("docs/a.md", new string('t', 300), new DocumentFacts(null, null, null), 4, 1, null, null, null);

        var documentWritten = JObject.Parse(JsonSerializer.Serialize(document, Json.WireOptions));

        foreach (var written in new[] { JObject.Parse(JsonSerializer.Serialize(passage, Json.WireOptions)), JObject.Parse(JsonSerializer.Serialize(pointer, Json.WireOptions)) })
            written["key"]!.Value<string>().Should().Be(key);
        JObject.Parse(JsonSerializer.Serialize(section, Json.WireOptions))["heading"]!.Value<string>().Should().Be(heading);
        documentWritten["title"]!.Value<string>().Should().Be(new string('t', 200) + "…", "a label that is not an identifier is still cut at 200");
    }

    /// <summary>
    /// A source id is bounded where it is listed, because an identifier is carried whole and nothing
    /// later could bound it: five ids of about 4,830 characters would make map answer 25,713. A
    /// document whose source id is over 1,024 characters is left out with a listing warning naming its
    /// first characters, as a file over DOCLENS_MAX_FILE_BYTES is. The ids here are made of six folders of 200
    /// characters, within the 255 a folder's name may hold and the 4,096 of a Linux path; macOS refuses a path of
    /// more than 1,024 bytes, so no source id there can pass the limit, and the test ends when the folders cannot be made.
    /// </summary>
    [Fact]
    public async Task ASourceIdLongerThan1024Characters_IsLeftOutWhereItIsListed_WithAWarning()
    {
        var deep = Enumerable.Range(0, 6).Aggregate(_handbook.Root, (path, i) => Path.Combine(path, new string((char)('a' + i), 200)));
        try
        {
            Directory.CreateDirectory(deep);
        }
        catch (PathTooLongException) when (OperatingSystem.IsMacOS())
        {
            return;
        }
        for (var i = 0; i < 5; i++)
            File.WriteAllText(Path.Combine(deep, $"note-{i}.md"), $"# Note {i}\n\nA note too deep to name.\n");
        var ids = Enumerable.Range(0, 5).Select(i => Path.GetRelativePath(_handbook.Root, Path.Combine(deep, $"note-{i}.md")).Replace(Path.DirectorySeparatorChar, '/')).ToList();
        ids.Should().OnlyContain(id => id.Length > 1024);

        using var tools = await LoadAsync();

        tools.Store.Scalar<long>("SELECT count(*) FROM sources WHERE length(id) > 1024").Should().Be(0);
        tools.LastSyncReport!.ListingWarnings.Should().Equal(ids.Order(StringComparer.Ordinal)
            .Select(id => $"{QuotedText.Of(id, 100)}: a source id of {id.Length} characters is over the 1024-character limit, skipped"));
        JsonSerializer.Serialize(await tools.MapAsync(CancellationToken.None), Json.WireOptions)
            .Should().NotContain(new string('x', 200)).And.NotContain(new string('a', 200));
    }
}
