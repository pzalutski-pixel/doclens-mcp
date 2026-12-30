using FluentAssertions;

namespace DocLensMcp.Tests;

// A front matter block is read by its format's own parser, YAML's event parser or TOML's, and is
// front matter when it is a mapping or table holding a key and a value. The cases are valid YAML and
// TOML a hand-written reader misreads: a wrapped quoted value, a value that is only an anchor or a
// tag, a plain value over two lines, an escaped quote, anchors and aliases, a quoted TOML key with a
// dot in it, and Status with a capital. Parser input is bounded at 64 KiB and 64 levels of nesting,
// so no nesting reaches the stack.
public sealed class FrontMatterByItsFormatTests
{
    private static StructuredDocument Read(string text) => new MarkdownFormat().Parse(text);

    /// <summary>A wrapped quoted description is one value, and the deprecated status beside it is kept.</summary>
    [Fact]
    public void AWrappedQuotedValue_IsOneValue_AndTheStatusIsKept()
    {
        var document = Read("---\ntitle: Leave\nstatus: deprecated\ndescription: \"a long description\n  that wraps\"\n---\nBody.\n");

        document.Title.Should().Be("Leave");
        document.Status.Should().Be("deprecated");
        document.Metadata.Should().Equal(new Dictionary<string, string> { ["description"] = "a long description that wraps" });
        document.AfterFrontMatter().Should().Be("Body.");
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>A value that is only an anchor or a tag opens the structure under it, and a plain value may run over lines.</summary>
    [Theory]
    [InlineData("---\ntitle: Leave\ndefaults: &d\n  a: 1\nstatus: approved\n---\nBody.\n", null, null)]
    [InlineData("---\ntitle: Leave\ntags: !!seq\n  - a\nstatus: !!str approved\n---\nBody.\n", "tags", "a")]
    [InlineData("---\ntitle: Leave\nsummary: one\n  two\nstatus: approved\n---\nBody.\n", "summary", "one two")]
    public void AnAnchorOrTagOnlyValue_OrAPlainValueOverLines_IsWhatYamlReads(string text, string? key, string? value)
    {
        var document = Read(text);

        document.Title.Should().Be("Leave");
        document.Status.Should().Be("approved");
        document.Metadata.Should().Equal(key == null ? new Dictionary<string, string>() : new Dictionary<string, string> { [key] = value! });
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>A quoted value is what its quotes hold, its escapes read as its format reads them.</summary>
    [Theory]
    [InlineData("---\ntitle: \"Say \\\"hi\\\" \\u00e9\"\n---\nBody.\n")]
    [InlineData("+++\ntitle = \"Say \\\"hi\\\" \\u00e9\"\n+++\nBody.\n")]
    public void AnEscapedQuote_IsReadAsItsFormatReadsIt(string text)
    {
        Read(text).Title.Should().Be("Say \"hi\" é");
    }

    /// <summary>The title and the status are the document's whatever the case their keys are written in.</summary>
    [Theory]
    [InlineData("---\nTitle: Leave\nStatus: approved\n---\nBody.\n")]
    [InlineData("+++\nTITLE = \"Leave\"\nStatus = \"approved\"\n+++\nBody.\n")]
    public void TitleAndStatus_AreReadWhateverTheirCase(string text)
    {
        var document = Read(text);

        document.Title.Should().Be("Leave");
        document.Status.Should().Be("approved");
        document.Metadata.Should().BeEmpty();
    }

    /// <summary>A key and its other spelling are one key: the second statement is left out, and says so.</summary>
    [Fact]
    public void ATitleStatedAgainInAnotherCase_KeepsItsFirstValue_AndIsAWarning()
    {
        var document = Read("---\ntitle: Leave\nTitle: Other\n---\nBody.\n");

        document.Title.Should().Be("Leave");
        document.Warnings.Should().Equal("front matter key 'Title' on line 3 was stated on line 2; the value on line 2 is kept");
    }

    /// <summary>An anchor is no part of the value it names, and an alias is never expanded: it is no value an answer quotes.</summary>
    [Fact]
    public void AnAnchor_IsNoPartOfAValue_AndAnAliasIsNeverExpanded()
    {
        var document = Read("---\ntitle: Leave\na: &x one\nb: *x\nc: &y [1, 2]\nd: *y\n---\nBody.\n");

        document.Metadata.Should().Equal(new Dictionary<string, string> { ["a"] = "one", ["c"] = "1, 2" });
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// A key that holds a list of scalars keeps them, each as its format reads it, in either way YAML writes a list; an empty
    /// one says nothing. A list that holds anything else is no value, since the scalars beside it would pass for all of it.
    /// </summary>
    [Theory]
    [InlineData("---\ntags: [gdpr, 'a, b', 3, ~]\n---\nBody.\n", "gdpr, a, b, 3")]
    [InlineData("---\ntags:\n  - gdpr\n  - >-\n    two\n    lines\n---\nBody.\n", "gdpr, two lines")]
    [InlineData("---\ntags: []\nowner: hr\n---\nBody.\n", null)]
    [InlineData("---\ntags: [~]\nowner: hr\n---\nBody.\n", null)]
    [InlineData("---\ntags:\n  - name: Ann\n  - Bob\n---\nBody.\n", null)]
    [InlineData("---\ntags: [Bob, [x, y]]\n---\nBody.\n", null)]
    [InlineData("---\nother: &o x\ntags: [Bob, *o]\n---\nBody.\n", null)]
    [InlineData("---\ntags: {a: 1}\n---\nBody.\n", null)]
    [InlineData("+++\ntags = [\"gdpr\", 'x', 3, 2024-01-15] # all\n+++\nBody.\n", "gdpr, x, 3, 2024-01-15")]
    [InlineData("+++\ntags = []\n+++\nBody.\n", null)]
    [InlineData("+++\ntags = [\"Bob\", [1, 2]]\n+++\nBody.\n", null)]
    [InlineData("+++\ntags = [{a = 1}]\n+++\nBody.\n", null)]
    public void AListOfScalars_KeepsThem_AndAnyOtherListIsNoValue(string text, string? value)
    {
        var document = Read(text);

        document.Metadata.GetValueOrDefault("tags").Should().Be(value);
        document.AfterFrontMatter().Should().Be("Body.");
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>TOML's quoted key "a.b" is one key and its dotted key a.b another: neither is the other stated again.</summary>
    [Fact]
    public void ATomlQuotedKeyWithADot_IsNotTheDottedKey()
    {
        var document = Read("+++\ntitle = \"Leave\"\n\"a.b\" = 1\na.b = 2\nsite.\"google.com\" = true\n+++\nBody.\n");

        document.Metadata.Should().Equal(new Dictionary<string, string> { ["\"a.b\""] = "1", ["a.b"] = "2", ["site.\"google.com\""] = "true" });
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>A YAML block scalar is the one scalar it holds, folded or literal as its indicator says.</summary>
    [Fact]
    public void AYamlBlockScalar_IsItsValue()
    {
        var document = Read("---\ntitle: Leave\nsummary: >-\n  folded\n  text\nnotes: |2+\n    kept\n---\nBody.\n");

        document.Metadata.Should().Equal(new Dictionary<string, string> { ["summary"] = "folded text", ["notes"] = "  kept" });
    }

    /// <summary>A TOML multi-line string is the one scalar it holds, its line feed and all.</summary>
    [Fact]
    public void ATomlMultiLineString_IsItsValue()
    {
        var document = Read("+++\ntitle = \"\"\"Leave\npolicy\"\"\"\nabout = '''\nTwo lines\nof text.\n'''\n+++\nBody.\n");

        document.Title.Should().Be("Leave\npolicy");
        document.Metadata.Should().Equal(new Dictionary<string, string> { ["about"] = "Two lines\nof text.\n" });
    }

    /// <summary>A block longer than 64 KiB is not given to its parser: it is read as text, and says so.</summary>
    [Fact]
    public void ABlockLongerThanItsBound_IsReadAsText_AndSaysSo()
    {
        var document = Read("---\ntitle: Leave\nnote: " + new string('x', 70_000) + "\n---\n\nBody.\n");

        document.Title.Should().NotBe("Leave");
        document.Metadata.Should().BeEmpty();
        document.Warnings.Should().Contain("front matter on lines 1 to 4 is longer than 65536 characters; it is read as text");
    }

    /// <summary>
    /// A block nested ten thousand levels deep, in each format and each way it
    /// nests: the TOML parser descends by calling itself, and a stack overflow
    /// ends the process outright, so this test running to its end is the
    /// proof. Each is read as text, and says so.
    /// </summary>
    [Theory]
    [InlineData("+++\ntitle = \"Leave\"\ndeep = ", "[", "]", "\n+++\n")]
    [InlineData("+++\ntitle = \"Leave\"\ndeep = ", "{a=", "}", "\n+++\n")]
    [InlineData("---\ntitle: Leave\ndeep: ", "[", "]", "\n---\n")]
    [InlineData("---\ntitle: Leave\ndeep: ", "{a: ", "}", "\n---\n")]
    public void ABlockNestedTenThousandDeep_IsReadAsText_AndNeverReachesTheStack(string head, string open, string close, string tail)
    {
        var inner = open.EndsWith('=') || open.EndsWith(' ') ? "1" : "";
        var text = head + string.Concat(Enumerable.Repeat(open, 10_000)) + inner + string.Concat(Enumerable.Repeat(close, 10_000)) + tail + "Body.\n";

        var document = Read(text);

        document.Title.Should().NotBe("Leave");
        document.Warnings.Should().Contain("front matter on lines 1 to 4 nests deeper than 64 levels; it is read as text");
    }

    /// <summary>
    /// A block its parser fails on rather than reporting a syntax error —
    /// Tomlyn on a string the block ends inside an escape of, YamlDotNet on a
    /// tag it cannot read — is left unread and says so: the document is read,
    /// never failed for its front matter.
    /// </summary>
    [Theory]
    [InlineData("+++\n'':\"\\\n+++\nBody.\n", "ArgumentOutOfRangeException")]
    [InlineData("---\n!!2+~:\n---\nBody.\n", "ArgumentException")]
    public void ABlockItsParserFailsOn_IsReadAsText_AndSaysSo(string text, string fault)
    {
        var document = Read(text);

        document.Warnings.Should().Contain($"front matter on lines 1 to 3 could not be read by its parser, which failed with {fault}; it is read as text");
        document.Sections.Should().NotBeEmpty();
    }

    /// <summary>
    /// A document that opens with a thematic break and runs past 64 KiB to another rule is not front
    /// matter, since its line after the first --- is no key and value. It is read silently, because a
    /// warning would make every answer from it best effort.
    /// </summary>
    [Fact]
    public void ADocumentOpeningWithABreakThatRunsPastTheBound_IsReadSilently()
    {
        var paragraph = "This paragraph is long enough that eight hundred of them run well past the bound on a block.\n\n";
        var text = "---\n\n# Guide\n\n" + string.Concat(Enumerable.Repeat(paragraph, 800)) + "---\n\n## Appendix\n\ntext\n";

        var document = Read(text);

        document.Warnings.Should().BeEmpty();
        document.Title.Should().Be("Guide");
        document.Sections.Select(s => s.HeadingPath).Should().Equal("", "Guide", "Guide / Appendix");
    }

    /// <summary>
    /// A closed block that begins with a key and a value is front matter its writer meant. When its
    /// format refuses it, as for a title with an unquoted <c>: </c> or a bare word where TOML wants a
    /// quoted string, a warning names the refused line, so an answer from the document is best effort
    /// rather than silently without its status.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: ADR 7: Retry with backoff\nstatus: deprecated\n---\n# Retry with backoff\n\nBody.\n", 2)]
    [InlineData("---\ntitle: Retry with backoff\nstatus: deprecated: since 2026\n---\n# Retry with backoff\n\nBody.\n", 3)]
    [InlineData("+++\ntitle = \"Retry with backoff\"\nstatus = deprecated\n+++\n# Retry with backoff\n\nBody.\n", 3)]
    public void ABlockThatBeginsWithAKeyAndAValue_AndThatItsFormatRefuses_IsAWarningNamingTheLine(string text, int line)
    {
        var document = Read(text);

        document.Warnings.Should().Equal($"front matter on lines 1 to 4 is no {(text[0] == '-' ? "YAML" : "TOML")} its parser reads, "
            + $"from line {line}; it is read as text");
        document.Status.Should().BeNull();
        document.Sections.Should().NotBeEmpty();
    }

    /// <summary>A closed block that begins with no key and value and that its format refuses is content, as any text is, and says nothing.</summary>
    [Theory]
    [InlineData("---\nSome words to open with\nthen a key: and a value\n---\n")]
    [InlineData("---\n\n[not toml or yaml\n---\n")]
    public void ABlockThatBeginsWithNoKeyAndValue_AndThatItsFormatRefuses_IsContent_AndSaysNothing(string text)
    {
        Read(text + "Body.\n").Warnings.Should().BeEmpty();
    }

    /// <summary>A block nested to the bound is read: its structure is passed over, and the keys beside it kept.</summary>
    [Fact]
    public void ABlockNestedToItsBound_IsRead()
    {
        var yaml = Read("---\ntitle: Leave\ndeep: " + new string('[', 63) + new string(']', 63) + "\nstatus: approved\n---\nBody.\n");
        var toml = Read("+++\ntitle = \"Leave\"\ndeep = " + new string('[', 63) + new string(']', 63) + "\nstatus = \"approved\"\n+++\nBody.\n");

        foreach (var document in new[] { yaml, toml })
        {
            document.Title.Should().Be("Leave");
            document.Status.Should().Be("approved");
            document.Warnings.Should().BeEmpty();
        }
    }
}
