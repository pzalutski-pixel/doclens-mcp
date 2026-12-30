using System.Text;
using DocLensMcp.Ingestion.Text;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Text is read in the encoding it carries. UTF-16 without a byte-order mark is found by its NUL
// pattern, a NUL left in the text is stated, and an HTML page's own <meta> charset is read, with
// the legacy code pages registered. Each kind of decoding or parsing problem is its own reason,
// and a source is counted once under each kind it has.
public sealed class TextSaysWhatItIsTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>The format as the pipeline holds it: an HTML page decoded as every format is asked to decode.</summary>
    private static readonly IDocumentFormat _html = new HtmlFormat();

    private const string Text = "# Title\n\nHello world café\n";

    private const string Unsupported = "corpus-wide: 1 source has an unsupported content type and holds no sections: odd/blob.bin";

    private const string OneFormatWarning =
        "corpus-wide: 1 source has format warnings (part of its text could not be decoded or parsed as written): odd/latin.md";

    private void WriteBytes(string sourceId, byte[] bytes)
    {
        var path = _handbook.SourcePath(sourceId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddMinutes(3).UtcDateTime);
    }

    private static List<string> Warnings(TestTools tools, string sourceId) =>
        SourceWarningsJson.Parse(tools.Store.Scalar<string>("SELECT warnings FROM sources WHERE id = $id", ("$id", sourceId))).ToList();

    private static List<string> Sections(TestTools tools, string sourceId) =>
        tools.Corpus.Units.InSource(sourceId).Select(u => u.HeadingPath + ": " + u.Text).ToList();

    private async Task<TestTools> LoadAsync(DocLensConfig? config = null)
    {
        var tools = new TestTools(config ?? _handbook.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        return tools;
    }

    // ---- UTF-16 without a byte-order mark, and a NUL left in text --------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Utf16WithoutAByteOrderMark_IsFoundByItsNulPattern(bool bigEndian)
    {
        var bytes = new UnicodeEncoding(bigEndian, byteOrderMark: false).GetBytes(Text);

        DocumentText.Decode(bytes, declared: null).Should().Be(new DecodedText(Text, null));
    }

    [Fact]
    public async Task Utf16WithoutAByteOrderMark_IsReadIntoItsSections()
    {
        WriteBytes("wide/le.md", Encoding.Unicode.GetBytes(Text));
        WriteBytes("wide/be.md", Encoding.BigEndianUnicode.GetBytes(Text));
        using var tools = await LoadAsync();

        Sections(tools, "wide/le.md").Should().Equal("Title: Hello world café");
        Sections(tools, "wide/be.md").Should().Equal("Title: Hello world café");
        Warnings(tools, "wide/le.md").Should().BeEmpty();
    }

    [Fact]
    public void ANulLeftInTheText_IsStated()
    {
        DocumentText.Decode("# T\n\nA\0B\0C\n"u8, declared: null).Should().Be(new DecodedText("# T\n\nA\0B\0C\n",
            "2 NUL characters are in the text read as utf-8; it may be in another encoding"));
    }

    /// <summary>UTF-32 without a mark has pairs of NULs, not the UTF-16 pattern: it is read as UTF-8 and its NULs are stated.</summary>
    [Fact]
    public void Utf32WithoutAByteOrderMark_IsNotTakenForUtf16_AndItsNulsAreStated()
    {
        var bytes = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("ab");

        DocumentText.Decode(bytes, declared: null).Problem.Should().Be(
            "6 NUL characters are in the text read as utf-8; it may be in another encoding");
    }

    // ---- an HTML page names its own encoding ------------------------------------

    [Theory]
    [InlineData("<meta charset=\"iso-8859-1\">", new byte[] { 0x43, 0x61, 0x66, 0xE9 }, "Café")]
    [InlineData("<meta charset=windows-1252>", new byte[] { 0x93, 0x51, 0x94 }, "“Q”")]
    [InlineData("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=ISO-8859-2\">", new byte[] { 0xB3, 0x61 }, "ła")]
    public void AnHtmlPage_IsReadInTheEncodingItsMetaNames(string meta, byte[] body, string expected)
    {
        var bytes = Encoding.ASCII.GetBytes($"<html><head>{meta}<title>T</title></head><body><p>")
            .Concat(body).Concat(Encoding.ASCII.GetBytes("</p></body></html>")).ToArray();

        var decoded = _html.Decode(bytes);

        decoded.Problem.Should().BeNull();
        decoded.Text.Should().Contain("<p>" + expected + "</p>");
    }

    [Fact]
    public async Task AnHtmlFileOnDisk_IsReadInTheEncodingItsMetaNames()
    {
        WriteBytes("pages/meta.html", [.. "<html><head><meta charset=\"iso-8859-1\"><title>Meta</title></head><body><h1>Menu</h1><p>Caf"u8,
            0xE9, .. "</p></body></html>"u8]);
        using var tools = await LoadAsync();

        Sections(tools, "pages/meta.html").Should().Equal(": Meta", "Menu: Café");
        Warnings(tools, "pages/meta.html").Should().BeEmpty();
    }

    // ---- each kind of problem is its own reason --------------------------------

    /// <summary>
    /// A file no format reads and a byte UTF-8 cannot read are two reasons, not one warning reason that
    /// also counts the unsupported file. A source with both a replaced byte and front matter it never
    /// closes is counted once under format warnings, and its document states both.
    /// </summary>
    [Fact]
    public async Task EachKindOfProblem_IsItsOwnReason_AndASourceIsCountedOnceUnderItsKind()
    {
        WriteBytes("odd/blob.bin", [0x00, 0x01, 0x02]);
        WriteBytes("odd/latin.md", [.. "# Menu\n\nCaf"u8, 0xE9, .. "\n"u8]);
        var config = _handbook.Config with { IncludeGlobs = new[] { "**/*.md", "**/*.bin" } };
        using var tools = await LoadAsync(config);

        var reasons = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None))["reasons"]!.Values<string>();
        reasons.Should().Equal(Unsupported, OneFormatWarning);

        WriteBytes("odd/both.md", [.. "---\ntitle: Both\n\n# Both\n\nCaf"u8, 0xE9, .. "\n"u8]);
        reasons = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None))["reasons"]!.Values<string>();
        reasons.Should().Equal(Unsupported,
            "corpus-wide: 2 sources have format warnings (part of their text could not be decoded or parsed as written): odd/both.md, odd/latin.md");
        var map = TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        map["totals"]!["sourcesWithWarnings"]!.Value<int>().Should().Be(3, "three sources carry a warning of some kind");
        map["documents"]!.Single(d => d["source"]!.Value<string>() == "odd/both.md")["warnings"]!.Values<string>().Should().Equal(
            "1 byte sequence is not valid utf-8 and read as U+FFFD",
            "front matter opened on line 1 is never closed; the document is read as text from its first line");
    }
}
