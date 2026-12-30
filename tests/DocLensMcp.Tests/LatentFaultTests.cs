using System.Text;
using System.Text.Json;
using DocLensMcp.Ingestion.Text;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Three places where a shortcut would quietly give a wrong answer, each locked here. The wire never
// cuts a map's keys and builds a new map from them, where two long keys with one beginning would
// collide and fail the answer. A front matter key stated twice does not silently keep the last value.
// And bytes without a byte-order mark are read as UTF-16 only on what the whole sample shows: two
// bytes, "a" and a NUL, are not UTF-16 on the strength of the one byte pair they make, and a reading
// made on thin evidence says so.
public sealed class LatentFaultTests
{
    private static StructuredDocument Read(string text) => new MarkdownFormat().Parse(text);

    /// <summary>
    /// Two metadata keys that share their first 200 characters would be one key if cut, and a map
    /// built from the cut keys would throw. A key is bounded where the document declares it; only its
    /// value is cut on the wire.
    /// </summary>
    [Fact]
    public void TheWireCap_NeverBuildsAMapFromCutKeys()
    {
        var shared = new string('k', 200);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [shared + "-one"] = "first",
            [shared + "-two"] = new string('v', 500)
        };
        var document = new MapDocument("a.md", "A", new DocumentFacts(null, null, null), metadata, Array.Empty<MapHeading>(), Array.Empty<string>());

        var written = JObject.Parse(JsonSerializer.Serialize(document, Json.WireOptions));

        var keys = ((JObject)written["metadata"]!).Properties().Select(p => p.Name).ToList();
        keys.Should().Equal(shared + "-one", shared + "-two");
        written["metadata"]![shared + "-two"]!.Value<string>().Should().Be(new string('v', 200) + "…", "a value is still a quoted label");
    }

    /// <summary>A key stated twice keeps its first value and says so; the second is never taken silently.</summary>
    [Fact]
    public void AFrontMatterKeyStatedTwice_KeepsItsFirstValue_AndIsAWarning()
    {
        var document = Read("---\ntitle: First\nowner: hr\ntitle: Second\nowner: it\nowner: ops\n---\nBody.\n");

        document.Title.Should().Be("First");
        document.Metadata.Should().Equal(new Dictionary<string, string> { ["owner"] = "hr" });
        document.Warnings.Should().Equal(
            "front matter key 'title' on line 4 was stated on line 2; the value on line 2 is kept",
            "front matter key 'owner' on line 5 was stated on line 3; the value on line 3 is kept",
            "front matter key 'owner' on line 6 was stated on line 3; the value on line 3 is kept");
    }

    /// <summary>A key longer than a label may be is left out with a warning, rather than cut into a key another could share.</summary>
    [Fact]
    public void AFrontMatterKeyLongerThanALabel_IsLeftOut_AndIsAWarning()
    {
        var shared = new string('k', 200);
        var document = Read($"---\n{shared}a: one\n{shared}b: two\nowner: hr\n---\nBody.\n");

        document.Metadata.Should().Equal(new Dictionary<string, string> { ["owner"] = "hr" });
        document.Warnings.Should().Equal(
            "front matter line 2 has a key longer than 200 characters; it is left out",
            "front matter line 3 has a key longer than 200 characters; it is left out");
    }

    /// <summary>
    /// "a" and a NUL make one byte pair with UTF-16's pattern, but two bytes say nothing about an
    /// encoding: the text is read as UTF-8 and its NUL is stated.
    /// </summary>
    [Fact]
    public void TwoBytes_ANulAfterALetter_AreNotUtf16()
    {
        DocumentText.Decode(new byte[] { 0x61, 0x00 }, declared: null).Should().Be(new DecodedText("a\0",
            "1 NUL character is in the text read as utf-8; it may be in another encoding"));
    }

    /// <summary>
    /// The pattern in the first half of the sample and none in the second is
    /// half the pairs, and is not UTF-16: text that begins wide and goes on as
    /// UTF-8 would read as a run of CJK characters. The pattern must hold across the
    /// whole sample.
    /// </summary>
    [Fact]
    public void ThePatternInHalfTheSampleOnly_IsNotUtf16()
    {
        var bytes = Encoding.Unicode.GetBytes("abcdefghijklmnop").Concat(Encoding.UTF8.GetBytes("qrstuvwxyzABCDEFGHIJKLMNOPQRSTUV")).ToArray();

        var decoded = DocumentText.Decode(bytes, declared: null);

        decoded.Text.Should().StartWith("a\0b\0");
        decoded.Problem.Should().Be("16 NUL characters are in the text read as utf-8; it may be in another encoding");
    }

    /// <summary>
    /// Every pair with the pattern, and every character it would decode to a
    /// control character: not text in UTF-16 either. Read as UTF-8, the NULs
    /// are stated.
    /// </summary>
    [Fact]
    public void ThePatternWhoseDecodeIsNoText_IsNotUtf16()
    {
        var bytes = Enumerable.Range(1, 16).SelectMany(i => new byte[] { (byte)i, 0x00 }).ToArray();

        DocumentText.Decode(bytes, declared: null).Problem.Should().StartWith("16 NUL characters are in the text read as utf-8");
    }

    /// <summary>The text UTF-16 detection exists for is read as UTF-16: wide ASCII, and wide text with letters beyond it.</summary>
    [Theory]
    [InlineData("# Title\n\nHello world café\n")]
    [InlineData("# Überblick\n\nÄrger über Öl, Straße und Größe.\n")]
    public void WideTextWithoutAMark_IsStillUtf16(string text)
    {
        DocumentText.Decode(Encoding.Unicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null));
        DocumentText.Decode(Encoding.BigEndianUnicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null));
    }

    private const string Latin = "The quick brown fox. ";

    private const string Cyrillic = "Съешь же ещё этих мягких французских булок. ";

    /// <summary>
    /// Wide text without a mark that turns from Latin to Cyrillic, or back: 4,300 bytes of UTF-16LE
    /// whose Cyrillic half has the NUL pattern only in its spaces and stops. Asking for the pattern in
    /// half the pairs of each half would read it as UTF-8, a NUL beside every Latin letter, so UTF-16
    /// is told by the whole sample: the pattern in at least half its pairs, and in some of each half.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WideTextThatTurnsFromLatinToCyrillic_IsUtf16(bool cyrillicFirst)
    {
        var latin = string.Concat(Enumerable.Repeat(Latin, 50));
        var cyrillic = string.Concat(Enumerable.Repeat(Cyrillic, 25));
        var text = cyrillicFirst ? cyrillic + latin : latin + cyrillic;
        var bytes = Encoding.Unicode.GetBytes(text);
        bytes.Should().HaveCount(4300);

        DocumentText.Decode(bytes, declared: null).Should().Be(new DecodedText(text, null));
        DocumentText.Decode(Encoding.BigEndianUnicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null));
    }

    private const string LongCyrillic = "Съешь же ещё этих мягких французских булок, да выпей чаю. ";

    /// <summary>
    /// UTF-16LE without a mark, a short Latin opening and then Cyrillic whose spaces and punctuation
    /// alone have the NUL pattern. Half the pairs of the whole sample never have it, and asking for
    /// half would read the file as UTF-8, a NUL beside every Latin letter. UTF-16 is told by each half:
    /// the pattern in one pair of twenty of each, almost no stray NUL, and a decode that reads as text.
    /// </summary>
    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(30)]
    public void WideTextThatIsMostlyCyrillic_AfterAShortLatinOpening_IsUtf16(int latin)
    {
        var text = string.Concat(Enumerable.Repeat(Latin, latin)) + string.Concat(Enumerable.Repeat(LongCyrillic, 60));

        DocumentText.Decode(Encoding.Unicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null));
        DocumentText.Decode(Encoding.BigEndianUnicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null));
    }

    /// <summary>Text that begins wide and goes on as UTF-8 has the pattern in no part of its second half, and is not UTF-16.</summary>
    [Fact]
    public void WideTextThatGoesOnAsUtf8_IsNotUtf16()
    {
        var bytes = Encoding.Unicode.GetBytes(string.Concat(Enumerable.Repeat(Latin, 50)))
            .Concat(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Latin, 105)))).ToArray();

        DocumentText.Decode(bytes, declared: null).Problem.Should().Be("1050 NUL characters are in the text read as utf-8; it may be in another encoding");
    }

    /// <summary>
    /// UTF-8 records that each end with a NUL: the NUL falls as UTF-16LE's does in one byte pair of
    /// ten in each half, and the pairs decode as UTF-16 to letters (CJK), so the bytes are read as
    /// UTF-16 on a pattern in fewer than half the pairs, though they read as UTF-8 too. The choice
    /// stands and is stated: never CJK text with nothing said.
    /// </summary>
    [Fact]
    public void TextReadAsUtf16OnThinEvidence_SaysSo()
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("record number 00000\0", 60)));

        var decoded = DocumentText.Decode(bytes, declared: null);

        decoded.Text.Should().Be(Encoding.Unicode.GetString(bytes));
        decoded.Problem.Should().Be("read as utf-16 by its NULs, which fall as UTF-16's do in only 60 of the first 600 byte pairs, "
            + "though the bytes read as UTF-8 too; it may be UTF-8 with NULs in it");
    }

    /// <summary>
    /// Wide text whose pattern is in fewer than half its pairs but which no UTF-8 reads as text, as
    /// mostly Cyrillic text with a control byte in every pair as UTF-8 reads it, says nothing: the
    /// pattern is thin, but nothing else reads the bytes.
    /// </summary>
    [Fact]
    public void WideTextOnAThinPatternThatNoUtf8Reads_SaysNothing()
    {
        var text = string.Concat(Enumerable.Repeat(Latin, 10)) + string.Concat(Enumerable.Repeat(LongCyrillic, 60));

        DocumentText.Decode(Encoding.Unicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null));
    }

    /// <summary>
    /// UTF-8 with NULs read as UTF-16 on a thin pattern is warned unless its high bytes agree as one
    /// script's do: records ending in a NUL with a tab where a high byte stands, and short lines and a
    /// table with a NUL every twentieth byte, would otherwise read as Devanagari and Gurmukhi with
    /// nothing said. Comma-separated digits ending in a NUL share a comma's high byte, and are warned
    /// too, since one shared high byte taken for one script would read them as Glagolitic.
    /// </summary>
    [Theory]
    [InlineData("records")]
    [InlineData("lines")]
    [InlineData("table")]
    [InlineData("commas")]
    public void Utf8WithNulsWhoseHighBytesDisagree_IsWarned(string kind)
    {
        var bytes = kind switch
        {
            "records" => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 300).Select(i => FormattableString.Invariant($"{i:D5}\tok\n\0")))),
            "lines" => WithANulEveryTwentiethByte(string.Concat(Enumerable.Range(0, 400).Select(i => FormattableString.Invariant($"- {i % 10}\n")))),
            "commas" => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 300)
                .Select(i => string.Join(",", Enumerable.Range(0, 10).Select(k => (i >> k) & 1)) + "\0"))),
            _ => WithANulEveryTwentiethByte("id\tname\tqty\n"
                + string.Concat(Enumerable.Range(0, 200).Select(i => FormattableString.Invariant($"{i}\titem{i % 7}\t{i * 3 % 17}\n")))),
        };

        var decoded = DocumentText.Decode(bytes, declared: null);

        decoded.Problem.Should().StartWith("read as utf-16 by its NULs, which fall as UTF-16's do in only ")
            .And.Contain(" byte pairs, though the bytes read as UTF-8 too; it may be UTF-8 with NULs in it");
    }

    /// <summary>UTF-8 with a NUL written before every twentieth byte, at an odd offset: where UTF-16LE's high byte stands.</summary>
    private static byte[] WithANulEveryTwentiethByte(string text)
    {
        var bytes = new List<byte>();
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            if (bytes.Count % 20 == 19)
                bytes.Add(0);
            bytes.Add(b);
        }
        return bytes.ToArray();
    }

    /// <summary>
    /// Wide text in a script whose letters' high byte is a blank to UTF-8 (Devanagari's 0x09 a tab,
    /// Gurmukhi's 0x0A a line feed, Telugu's 0x0C a form feed, Malayalam's 0x0D a carriage return) has
    /// the NUL pattern only in its spaces, and its bytes read as UTF-8 too. Nine in ten pairs outside
    /// the pattern carry one of those blocks' high bytes, so it is read as UTF-16 with nothing said,
    /// in one script or in two, as Hindi and Punjabi in one text.
    /// </summary>
    [Theory]
    [InlineData("hindi", "मेरा नाम राम है। मैं दिल्ली में रहता हूँ। मेरे पिता सरकारी दफ्तर में काम करते हैं। मेरी माता घर पर रहती हैं।")]
    [InlineData("nepali", "मेरो नाम सीता हो। म पोखरामा बस्छु। मेरो घर ताल नजिक छ। हिमाल धेरै सुन्दर छ। मेरो बुबा सरकारी दफ्तरमा काम गर्नुहुन्छ।")]
    [InlineData("sanskrit", "सत्यमेव जयते नानृतं सत्येन पन्था विततो देवयानः। विद्या ददाति विनयं विनयाद् याति पात्रताम्।")]
    [InlineData("punjabi", "ਮੇਰਾ ਨਾਮ ਸੀਤਾ ਹੈ। ਮੇਰੀ ਮਾਤਾ ਦਾ ਨਾਮ ਰਾਣੀ ਹੈ। ਸਾਡਾ ਪਿੰਡ ਨਦੀ ਦੇ ਨੇੜੇ ਹੈ। ਪਿਤਾ ਜੀ ਰੋਜ਼ ਸਵੇਰੇ ਸੈਰ ਕਰਦੇ ਹਨ।")]
    [InlineData("telugu", "నా పేరు రాము. నేను హైదరాబాదులో ఉంటాను. మా నాన్న ఉపాధ్యాయుడు. మా అమ్మ ఇంట్లో పని చేస్తుంది.")]
    [InlineData("malayalam", "എന്റെ പേര് സീത. ഞാൻ തിരുവനന്തപുരത്ത് താമസിക്കുന്നു. എന്റെ വീട് പുഴയുടെ അരികിലാണ്. രാത്രി മഴ പെയ്തു.")]
    [InlineData("hindi and punjabi", "राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ राम ਰਾਮ")]
    public void WideTextWhoseHighBytesAreBlanksToUtf8_SaysNothing(string language, string sentence)
    {
        var text = string.Join("\n", Enumerable.Repeat(sentence, 20));

        DocumentText.Decode(Encoding.Unicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null), $"{language} as UTF-16LE");
        DocumentText.Decode(Encoding.BigEndianUnicode.GetBytes(text), declared: null).Should().Be(new DecodedText(text, null), $"{language} as UTF-16BE");
    }

    /// <summary>
    /// Wide box drawing, U+2550 to U+257F, has a high byte printable to UTF-8 (0x25, a percent sign),
    /// so it reads as UTF-8 too and falls outside the blank-byte scripts. It is read as UTF-16 and
    /// decoded as written, with the thin-evidence sentence: a known limit, a hedge and never a misread.
    /// </summary>
    [Fact]
    public void WideBoxDrawing_IsReadAsUtf16_WithTheThinEvidenceSentence()
    {
        var text = string.Concat(Enumerable.Repeat("╔══════════╗\n║ab══════cd║\n╚══════════╝\n", 40));
        var bytes = new UnicodeEncoding(false, false).GetBytes(text);

        var (encoding, thin) = Utf16WithoutMark.Tell(bytes);

        encoding.Should().NotBeNull("the NUL pattern tells UTF-16LE");
        encoding!.WebName.Should().Be("utf-16");
        encoding.GetString(bytes).Should().Be(text);
        thin.Should().Be("read as utf-16 by its NULs, which fall as UTF-16's do in only 280 of the first 1560 byte pairs, "
            + "though the bytes read as UTF-8 too; it may be UTF-8 with NULs in it");
    }

    /// <summary>
    /// Box drawing of U+2500 to U+254F as a rule, a titled rule and a box, in either byte order. Its
    /// commonest character, ─ U+2500, has a NUL low byte (0x00 0x25 as UTF-16LE writes it), the other
    /// byte order's NUL pattern, so the line ends tell the order: UTF-16LE writes a line feed 0x0A 0x00,
    /// which UTF-16BE would read as U+0A00, no character at all. Each reads as written with nothing
    /// said, never as the other order's percent signs or as UTF-8 with NULs in it.
    /// </summary>
    [Theory]
    [InlineData("rule", false)]
    [InlineData("rule", true)]
    [InlineData("titled rule", false)]
    [InlineData("titled rule", true)]
    [InlineData("box", false)]
    [InlineData("box", true)]
    public void WideBoxDrawingWhoseLowByteIsANul_IsReadAsWritten_ItsLineEndsTellingTheByteOrder(string kind, bool bigEndian)
    {
        var line = kind switch
        {
            "rule" => new string('─', 40) + "\n",
            "titled rule" => "Title\n" + new string('─', 40) + "\n",
            _ => "┌──────────┐\n│ab──────cd│\n└──────────┘\n"
        };
        var text = string.Concat(Enumerable.Repeat(line, 40));

        DocumentText.Decode(new UnicodeEncoding(bigEndian, byteOrderMark: false).GetBytes(text), declared: null)
            .Should().Be(new DecodedText(text, null), $"a {kind} as {(bigEndian ? "UTF-16BE" : "UTF-16LE")}");
    }

    /// <summary>
    /// The bound on telling the byte order by line ends: five-byte UTF-8 records ending in a line feed
    /// and a NUL put their line feeds at even and odd offsets in turn. No byte order reads every line
    /// end as one, so the line ends tell nothing and the bytes are read as the UTF-8 they are, the NULs
    /// named, never as UTF-16 on the strength of half of them.
    /// </summary>
    [Fact]
    public void Utf8RecordsWhoseLineEndsFallAtBothOffsets_AreNotReadAsUtf16()
    {
        var text = string.Concat(Enumerable.Repeat("abc\n\0", 300));

        var decoded = DocumentText.Decode(Encoding.UTF8.GetBytes(text), declared: null);

        decoded.Text.Should().Be(text);
        decoded.Problem.Should().StartWith("300 NUL characters are in the text read as utf-8");
    }

    /// <summary>
    /// UTF-8 records whose NULs fall as neither byte order's pattern does, but whose every 0x0A byte
    /// stands in one order's line feed (at even offsets in the first record, odd in the second), are
    /// read as UTF-16 by their line ends alone and say the evidence was thin: the bytes read as UTF-8
    /// too, and a NUL low byte on any character but box drawing's ─ is what UTF-8 with NULs holds.
    /// </summary>
    [Theory]
    [InlineData("\n\0a \0a", "utf-16")]
    [InlineData(" \0\0\n", "utf-16BE")]
    public void Utf8RecordsReadAsUtf16ByTheirLineFeedsAlone_SayTheEvidenceWasThin(string record, string encoding)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(record, 300)));

        var (told, thin) = Utf16WithoutMark.Tell(bytes);

        told.Should().NotBeNull("every 0x0A byte stands in one byte order's line feed");
        told!.WebName.Should().Be(encoding);
        thin.Should().Be($"read as {encoding} by its line feeds, though its NULs fall as neither byte order's do "
            + "and the bytes read as UTF-8 too; it may be UTF-8 with NULs in it");
    }

    /// <summary>
    /// A known limit, pinned: a character whose low byte is 0x0A (┊ U+250A here, as 上 U+4E0A and
    /// Њ U+040A are) puts a 0x0A byte outside a line feed, so the line ends tell nothing, and a dashed
    /// box of ┊ and ─ is read by its NUL pattern, which ─ makes the other byte order's: ┊ as ਥ U+0A25,
    /// ─ as a percent sign, with nothing said.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADashedBoxOfU250A_TurnsTheLineFeedRuleOff_AndReadsAsTheOtherByteOrder(bool bigEndian)
    {
        var text = string.Concat(Enumerable.Repeat("┊" + new string('─', 38) + "┊\n", 40));
        var bytes = new UnicodeEncoding(bigEndian, byteOrderMark: false).GetBytes(text);

        var decoded = DocumentText.Decode(bytes, declared: null);

        decoded.Should().Be(new DecodedText(new UnicodeEncoding(!bigEndian, byteOrderMark: false).GetString(bytes), null));
        decoded.Text.Should().StartWith("ਥ" + new string('%', 38) + "ਥ\u0A00");
    }

    /// <summary>
    /// A rule of ═ U+2550 alone as UTF-16, in either byte order, whose only NULs are its line feeds'.
    /// In a 4096-byte sample, lines of 18 characters put a line feed in one pair of twenty or more of
    /// each half, so the pattern holds thinly and the rule reads as written with the thin-evidence
    /// warning; lines of 19 fall short in the first half, neither the pattern nor the line ends tell,
    /// and the bytes are read as the UTF-8 they also are, their NULs named.
    /// </summary>
    [Theory]
    [InlineData(18, false)]
    [InlineData(18, true)]
    [InlineData(19, false)]
    [InlineData(19, true)]
    public void ARuleOfU2550_IsHedgedUpToEighteenCharactersALine_AndReadAsUtf8FromNineteen(int length, bool bigEndian)
    {
        var text = string.Concat(Enumerable.Repeat(new string('═', length) + "\n", 150));
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: false);
        var bytes = encoding.GetBytes(text);

        var decoded = DocumentText.Decode(bytes, declared: null);

        decoded.Should().Be(length == 18
            ? new DecodedText(text, $"read as {encoding.WebName} by its NULs, which fall as UTF-16's do in only 107 of the first 2048 byte pairs, "
                + "though the bytes read as UTF-8 too; it may be UTF-8 with NULs in it")
            : new DecodedText(Encoding.UTF8.GetString(bytes), "150 NUL characters are in the text read as utf-8; it may be in another encoding"));
    }

    /// <summary>
    /// UTF-8 records whose NULs fall as neither byte order's do, whose line feeds all stand as
    /// UTF-16LE's, and whose only NUL-low-byte character is ─ U+2500, but whose other pairs ("ab" and
    /// "cd", a percent sign and a space) are neither one NUL nor box drawing. The exemption for ─ holds
    /// only where all but one pair in twenty hold one NUL or are box drawing, so these say the evidence
    /// was thin rather than read as CJK and ─ with nothing said.
    /// </summary>
    [Theory]
    [InlineData("ab\0%cd\n\0")]
    [InlineData("\n\0% \0%")]
    public void Utf8RecordsWhoseOtherPairsAreNoBoxDrawing_SayTheEvidenceWasThin(string record)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(record, 300)));

        var (told, thin) = Utf16WithoutMark.Tell(bytes);

        told!.WebName.Should().Be("utf-16", "every 0x0A byte stands in UTF-16LE's line feed");
        thin.Should().Be("read as utf-16 by its line feeds, though its NULs fall as neither byte order's do "
            + "and the bytes read as UTF-8 too; it may be UTF-8 with NULs in it");
    }

    /// <summary>
    /// Known limits, pinned: a rule of ═ U+2550 alone in a 4096-byte sample is hedged for lines of 2
    /// to 18 characters, and a rule of one ═ a line, whose line feeds put a NUL in every other pair,
    /// holds the NUL pattern in half its pairs, evidence no thinner than wide text's, and is read as
    /// UTF-16 with nothing said.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void ARuleOfU2550_OfOneCharacterALine_SaysNothing_AndOfTwo_IsHedged(int length, bool bigEndian)
    {
        var line = new string('═', length) + "\n";
        var text = string.Concat(Enumerable.Repeat(line, 4096 / (line.Length * 2) + 1));
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: false);

        var decoded = DocumentText.Decode(encoding.GetBytes(text), declared: null);

        decoded.Text.Should().Be(text);
        if (length == 1)
            decoded.Problem.Should().BeNull();
        else
            decoded.Problem.Should().StartWith($"read as {encoding.WebName} by its NULs, which fall as UTF-16's do in only ");
    }

    /// <summary>
    /// Known limits, pinned: box drawing among characters with a 0x0A byte (CJK's 上 U+4E0A, Serbian
    /// Њ U+040A, Maltese Ċ U+010A, and Gurmukhi and Gujarati, whose every letter's high byte is 0x0A)
    /// as UTF-16 in either byte order. The 0x0A bytes outside a line feed turn the line-feed rule off,
    /// and ─ makes the other byte order's pattern where the spaces and letters make this one's, so
    /// neither holds and the bytes are read as UTF-8 with their NULs named.
    /// </summary>
    [Theory]
    [InlineData("配置 以上是服务器的配置。")]
    [InlineData("Подешавања — Његош")]
    [InlineData("Ċentru tal-konfigurazzjoni")]
    [InlineData("ਸਰਵਰ ਸੈਟਿੰਗਾਂ ਪੜ੍ਹਦਾ ਹੈ।")]
    [InlineData("સર્વર સેટિંગ્સ વાંચે છે.")]
    public void BoxDrawingAmongCharactersWhoseLowByteIs0x0A_IsReadAsUtf8_ItsNulsNamed(string words)
    {
        var box = "┌──────────────┬──────────┐\n│ Name         │ Value    │\n├──────────────┼──────────┤\n│ Timeout      │ 30       │\n└──────────────┴──────────┘\n";
        var text = words + "\n────────\n\n" + words + "\n\n" + box + box;

        foreach (var bigEndian in new[] { false, true })
        {
            var decoded = DocumentText.Decode(new UnicodeEncoding(bigEndian, byteOrderMark: false).GetBytes(text), declared: null);

            decoded.Text.Should().NotBe(text);
            decoded.Problem.Should().Contain("NUL characters are in the text read as utf-8");
        }
    }

    /// <summary>
    /// A 289-character README whose headings are underlined with ─ and whose prose holds one ’ and one
    /// —, as UTF-16 in either byte order with either line end. ─ makes the other byte order's pattern,
    /// so the line feeds tell the order; ’ and — are two pairs of 289 that are neither one NUL nor box
    /// drawing, within the one pair in twenty the exemption tolerates, so it reads as written unhedged.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AReadmeUnderlinedWithBoxDrawing_WithACurlyApostropheAndAnEmDash_ReadsAsWritten(bool bigEndian, bool crlf)
    {
        var text = "doclens\n───────\n\nAn MCP server that answers exact, source-cited questions over a corpus of prose.\n\nInstall\n───────\n\n"
            + "Run the installer, then point it at your docs folder. It’s quick — a minute or so.\n\nUsage\n─────\n\n"
            + "  doclens load ./docs\n  doclens eval ./fixtures\n\nSee the licence for terms.\n";
        text.Length.Should().Be(289);
        text = crlf ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text;

        DocumentText.Decode(new UnicodeEncoding(bigEndian, byteOrderMark: false).GetBytes(text), declared: null)
            .Should().Be(new DecodedText(text, null));
    }

    /// <summary>
    /// A key first stated with a list, then with a scalar: the first statement holds and has no value
    /// an answer can quote, so no value is kept, and the warning says the later line is left out
    /// rather than that a value was kept.
    /// </summary>
    [Fact]
    public void AKeyStatedAgain_AfterAStatementWithNoValue_SaysNoValueWasKept()
    {
        var document = Read("---\ntitle: Leave\nstatus: [draft]\nstatus: approved\n---\nBody.\n");

        document.Title.Should().Be("Leave");
        document.Status.Should().BeNull();
        document.Warnings.Should().Equal("front matter key 'status' on line 4 was stated on line 3; line 4 is left out");
    }
}
