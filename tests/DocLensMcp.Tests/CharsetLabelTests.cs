using System.Text;
using DocLensMcp.Ingestion.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

// A charset label is read as the web reads it. A page whose meta says utf-16 is read as UTF-8,
// as every browser reads it, not as UTF-16 with its ASCII bytes paired into CJK characters; a
// page whose meta says iso-8859-1 or us-ascii is read with windows-1252's characters. Labels go
// through the WHATWG Encoding Standard's table: ASCII whitespace stripped, ASCII letters
// lowercased; in a meta, a UTF-16 label means UTF-8 and x-user-defined windows-1252; and a
// declared single-byte encoding the bytes contradict, by being UTF-8, is stated.
public sealed class CharsetLabelTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private static readonly IDocumentFormat _html = new HtmlFormat();

    private static byte[] Page(string meta, byte[] body) =>
        Encoding.ASCII.GetBytes($"<html><head>{meta}<title>T</title></head><body><p>")
            .Concat(body).Concat(Encoding.ASCII.GetBytes("</p></body></html>")).ToArray();

    public static TheoryData<string, byte[], string> Labels => new()
    {
        // A UTF-16 label in a meta the ASCII prescan found: the page is UTF-8.
        { "<meta charset=\"utf-16\">", "Café"u8.ToArray(), "Café" },
        { "<meta charset=UTF-16LE>", "Café"u8.ToArray(), "Café" },
        { "<meta charset='utf-16be'>", "Café"u8.ToArray(), "Café" },
        { "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=unicode\">", "Café"u8.ToArray(), "Café" },
        // The Latin-1 and ASCII labels name windows-1252.
        { "<meta charset=\"iso-8859-1\">", [0x80, 0x35], "€5" },
        { "<meta charset=\"us-ascii\">", [0x43, 0x61, 0x66, 0xE9], "Café" },
        { "<meta charset=\"latin1\">", [0x93, 0x51, 0x94], "“Q”" },
        { "<meta charset=\"ascii\">", [0x85], "…" },
        { "<meta charset=\"x-user-defined\">", [0x80], "€" },
        // Whitespace around a label and upper case are the same label.
        { "<meta charset=\"\tISO-8859-2 \">", [0xB3, 0x61], "ła" },
        { "<meta charset=\"KOI8-R\">", [0xC1], "а" },
        // A label the table does not hold is skipped, as a browser's prescan skips it, and the next one is read.
        { "<meta charset=\"bogus\"><meta charset=\"windows-1252\">", [0x93, 0x51, 0x94], "“Q”" },
        { "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=bogus\"><meta charset=\"latin1\">", [0x93, 0x51, 0x94], "“Q”" },
        { "<meta charset=\"bogus\">", "Café"u8.ToArray(), "Café" },
        // A meta whose charset attribute names no label is skipped whole, its http-equiv included, as the prescan skips it.
        { "<meta charset=\"bogus\" http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1252\">", "Café"u8.ToArray(), "Café" },
        { "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1252\" charset=\"bogus\">", "Café"u8.ToArray(), "Café" },
        { "<meta charset=\"\" http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1252\">", "Café"u8.ToArray(), "Café" },
        { "<meta charset=\"bogus\" http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\"><meta charset=\"latin1\">", [0x93, 0x51, 0x94], "“Q”" },
    };

    [Theory]
    [MemberData(nameof(Labels))]
    public void AMetasLabel_IsReadAsTheWebReadsIt(string meta, byte[] body, string expected)
    {
        var decoded = _html.Decode(Page(meta, body));

        decoded.Problem.Should().BeNull();
        decoded.Text.Should().Contain("<p>" + expected + "</p>");
    }

    /// <summary>An encoding the standard names and this build cannot decode is stated, and the page is read as UTF-8.</summary>
    [Theory]
    [InlineData("iso-8859-16")]
    [InlineData("iso-2022-kr")]
    public void AnEncodingThisBuildCannotDecode_IsStated(string label)
    {
        var decoded = _html.Decode(Page($"<meta charset=\"{label}\">", "Café"u8.ToArray()));

        decoded.Text.Should().Contain("<p>Café</p>");
        decoded.Problem.Should().Be($"declared encoding '{label}' is not one this build reads; read as UTF-8");
    }

    /// <summary>Only ASCII letters are lowercased: a Kelvin sign is not a K, so "Koi8-r" names nothing.</summary>
    [Fact]
    public void OnlyAsciiLettersAreLowercased()
    {
        EncodingLabels.Name("Koi8-r").Should().BeNull();
        EncodingLabels.Name(" Koi8-R\n").Should().Be("KOI8-R");
    }

    /// <summary>
    /// A page that declares windows-1252 and holds UTF-8: read as it declares,
    /// as a browser reads it, and the contradiction is stated rather than kept
    /// silently as "CafÃ©".
    /// </summary>
    [Fact]
    public void ADeclaredSingleByteEncoding_TheBytesContradict_IsStated()
    {
        var decoded = _html.Decode(Page("<meta charset=\"windows-1252\">", "Café crème brûlée"u8.ToArray()));

        decoded.Text.Should().Contain("<p>CafÃ© crÃ¨me brÃ»lÃ©e</p>");
        decoded.Problem.Should().Be("the bytes are UTF-8 with characters beyond ASCII, and the declared encoding is windows-1252; "
            + "read as windows-1252");
    }

    /// <summary>Bytes that are no UTF-8 under a single-byte declaration are that encoding's, and nothing is said.</summary>
    [Fact]
    public void ADeclaredSingleByteEncoding_TheBytesAgreeWith_IsNotStated()
    {
        _html.Decode(Page("<meta charset=\"windows-1252\">", [0x43, 0x61, 0x66, 0xE9]))
            .Should().Be(new DecodedText("<html><head><meta charset=\"windows-1252\"><title>T</title></head><body><p>Café</p></body></html>", null));
    }

    /// <summary>A file on disk whose meta says utf-16 is read into its sections as UTF-8, with no warning.</summary>
    [Fact]
    public async Task AnHtmlFileWhoseMetaSaysUtf16_IsReadAsUtf8()
    {
        var path = _handbook.SourcePath("pages/wide.html");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, "<html><head><meta charset=\"utf-16\"><title>Wide</title></head><body><h1>Menu</h1><p>Café</p></body></html>"u8.ToArray());
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddMinutes(3).UtcDateTime);
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        tools.Corpus.Units.LiveInSource("pages/wide.html").Select(u => u.HeadingPath + ": " + u.Text).Should().Equal(": Wide", "Menu: Café");
        tools.Store.Scalar<string>("SELECT warnings FROM sources WHERE id = $id", ("$id", "pages/wide.html")).Should().BeNull();
    }

    /// <summary>
    /// One accented capital before punctuation in windows-1252 is one byte
    /// pair UTF-8 could read — "CAFÉ…" is C9 85, U+0245 — which says nothing
    /// about the bytes, so no warning calls them UTF-8. It takes more than one
    /// sequence beyond ASCII for the bytes to contradict a single-byte
    /// declaration.
    /// </summary>
    [Fact]
    public void OneSequenceUtf8CouldRead_DoesNotContradictASingleByteDeclaration()
    {
        _html.Decode(Page("<meta charset=\"windows-1252\">", [0x43, 0x41, 0x46, 0xC9, 0x85]))
            .Should().Be(new DecodedText("<html><head><meta charset=\"windows-1252\"><title>T</title></head><body><p>CAFÉ…</p></body></html>", null));
    }
}
