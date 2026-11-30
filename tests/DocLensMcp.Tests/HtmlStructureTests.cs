using FluentAssertions;

namespace DocLensMcp.Tests;

// HTML is read as the HTML standard's parsing algorithm reads it, by AngleSharp. The content of a
// textarea, title, xmp, plaintext, noscript or template is never markup, so no heading or code
// block inside it is live; a pre's content is its text, nested pres and headings included; the code
// elements of one pre are one block in the first one's language; and --!> closes a comment.
public sealed class HtmlStructureTests
{
    private static StructuredDocument Read(string html) => new HtmlFormat().Parse(html);

    private const string Json = "{ \"id\": \"n31\", \"kind\": \"note\", \"text\": \"Kept.\" }";

    private static readonly string _block = "<pre><code class=\"language-json\">" + Json.Replace("\"", "&quot;", StringComparison.Ordinal) + "</code></pre>";

    private static IEnumerable<string> Paths(StructuredDocument document) => document.Sections.Select(s => s.HeadingPath);

    /// <summary>A textarea's content is its text, so a heading or a code block in it is neither.</summary>
    [Fact]
    public void AHeadingAndABlockInsideATextarea_AreItsText()
    {
        var document = Read($"<h1>Live</h1><textarea><h2>In textarea</h2>{_block}</textarea><p>after</p>");

        Paths(document).Should().Equal("Live");
        document.CodeBlocks.Should().BeEmpty("a pre inside a textarea is the textarea's text");
        document.Sections.Single().Text.Should().Contain("<h2>In textarea</h2>", "the textarea's text is read as the page shows it");
    }

    /// <summary>What the parsing algorithm reads as text, or holds apart from the page, holds no heading and no block.</summary>
    [Theory]
    [InlineData("title", "</title>")]
    [InlineData("xmp", "</xmp>")]
    [InlineData("plaintext", "")]
    [InlineData("noscript", "</noscript>")]
    [InlineData("template", "</template>")]
    [InlineData("iframe", "</iframe>")]
    [InlineData("noembed", "</noembed>")]
    [InlineData("noframes", "</noframes>")]
    [InlineData("script", "</script>")]
    [InlineData("style", "</style>")]
    public void AHeadingInsideAnElementWhoseContentIsNoMarkup_IsNoHeading(string element, string close)
    {
        var document = Read($"<h1>Live</h1><{element}><h2>Inside</h2>{_block}{close}<p>after</p>");

        Paths(document).Should().Equal("Live");
        document.CodeBlocks.Should().BeEmpty();
    }

    /// <summary>A title, an xmp or a plaintext is text the page shows; a script, a style, a noscript (scripting on) or a template is none.</summary>
    [Theory]
    [InlineData("title", "</title>", true)]
    [InlineData("xmp", "</xmp>", true)]
    [InlineData("plaintext", "", true)]
    [InlineData("noscript", "</noscript>", false)]
    [InlineData("template", "</template>", false)]
    [InlineData("script", "</script>", false)]
    [InlineData("style", "</style>", false)]
    public void TheTextOfAnElementWhoseContentIsNoMarkup_IsReadOnlyWhereThePageShowsIt(string element, string close, bool shown)
    {
        var text = Read($"<h1>Live</h1><p>kept</p><{element}><h2>Inside</h2>{close}").Sections.Single().Text;

        if (shown)
            text.Should().Be("kept\n\n<h2>Inside</h2>");
        else
            text.Should().Be("kept");
    }

    /// <summary>A heading inside a pre is the pre's text, and the code before it is kept.</summary>
    [Fact]
    public void AHeadingInsideAPre_IsThePresText_AndTheCodeBeforeItIsKept()
    {
        var document = Read($"<h1>Live</h1><pre><code class=\"language-json\">{Json}\n<h2>Inside pre</h2>\n</code></pre><p>after</p>");

        Paths(document).Should().Equal("Live");
        var block = document.CodeBlocks.Should().ContainSingle().Subject;
        block.Language.Should().Be("json");
        block.Content.Should().Be(Json + "\nInside pre", "nothing inside a pre is structure: its content is its text");
    }

    /// <summary>A pre inside a pre is the outer one's text, and no text is dropped.</summary>
    [Fact]
    public void APreInsideAPre_IsTheOuterOnesText_AndDropsNothing()
    {
        var document = Read($"<h1>Live</h1><pre><code class=\"language-text\">outer <pre><code class=\"language-json\">{Json}</code></pre> tail</code></pre><p>after</p>");

        var block = document.CodeBlocks.Should().ContainSingle().Subject;
        block.Language.Should().Be("text");
        block.Content.Should().Be($"outer {Json} tail");
        document.Sections.Single().Text.Should().Be($"```text\nouter {Json} tail\n```\n\nafter");
    }

    /// <summary>
    /// The code elements of one pre are one block, as the page shows them — a
    /// manual's synopsis is one pre of many inline code elements — in the
    /// language the first of them names: a later one naming none, or another,
    /// does not take the block's language away.
    /// </summary>
    [Fact]
    public void TheCodeElementsOfOnePre_AreOneBlock_InTheLanguageTheFirstNames()
    {
        var two = Read("<h1>Live</h1><pre><code class=\"language-json\">{ \"n\": \"a\" }</code>\n<code>{ \"n\": \"b\" }</code></pre>");
        var block = two.CodeBlocks.Should().ContainSingle().Subject;
        block.Language.Should().Be("json");
        block.Content.Should().Be("{ \"n\": \"a\" }\n{ \"n\": \"b\" }");

        Read($"<h1>Live</h1><pre><code class=\"language-json\">{Json}</code><code class=\"language-text\"></code></pre>")
            .CodeBlocks.Should().ContainSingle().Which.Language.Should().Be("json");
        Read("<h1>git-add</h1><pre class=\"content\"><code>git</code> <code>add</code> [<code>-v</code>]</pre>")
            .CodeBlocks.Should().ContainSingle().Which.Content.Should().Be("git add [-v]");
    }

    /// <summary>A block's language is named by its code element or, when that names none, by its pre, as language-x or lang-x.</summary>
    [Theory]
    [InlineData("<pre class=\"language-json\">", "</pre>")]
    [InlineData("<pre><code class=\"lang-json\">", "</code></pre>")]
    [InlineData("<pre class=\"lang-json\"><code>", "</code></pre>")]
    [InlineData("<pre class=\"language-text\"><code class=\"language-json\">", "</code></pre>")]
    public void ABlocksLanguage_IsNamedByItsCodeOrItsPre(string open, string close)
    {
        Read($"<h1>Live</h1>{open}{Json}{close}").CodeBlocks.Should().ContainSingle().Which.Language.Should().Be("json");
    }

    /// <summary>A heading opened inside a heading closes it, as the parsing algorithm does: neither heading is lost.</summary>
    [Fact]
    public void AHeadingOpenedInsideAHeading_ClosesIt()
    {
        var document = Read("<h1>Guide<h2>Setup</h2><p>body</p>");

        Paths(document).Should().Equal("Guide", "Guide / Setup");
        document.Title.Should().Be("Guide");
    }

    /// <summary>A comment ends where the standard ends it: --!> closes one, and the heading after it is a heading.</summary>
    [Fact]
    public void ACommentClosedByDashDashBang_EndsThere()
    {
        var document = Read("<h1>Live</h1><!-- note --!><h2>After</h2><p>x</p>");

        Paths(document).Should().Equal("Live", "Live / After");
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>A section commented out is no section, and its code block is no block.</summary>
    [Fact]
    public void ASectionInsideAComment_IsNoSection_AndItsBlockIsNoBlock()
    {
        var document = Read($"<h1>Live</h1><p>kept</p>\n<!--\n<h2>Old section</h2>\n{_block}\n-->\n<p>after</p>");

        Paths(document).Should().Equal("Live");
        document.Sections.Single().Text.Should().Be("kept\n\nafter");
        document.CodeBlocks.Should().BeEmpty();
    }

    /// <summary>CDATA is text only inside SVG or MathML, and markup there is that text; in HTML it is a comment the page never shows.</summary>
    [Fact]
    public void CData_IsTextInForeignContent_AndACommentInHtml()
    {
        var svg = Read($"<h1>Live</h1><svg><![CDATA[<h2>In CDATA</h2>{_block}]]></svg><p>after</p>");
        Paths(svg).Should().Equal("Live");
        svg.CodeBlocks.Should().BeEmpty();

        Read("<h1>Live</h1><p><![CDATA[hidden]]>shown</p>").Sections.Single().Text.Should().Be("shown");
    }

    /// <summary>An element whose content is not read, which the document never closes, swallows the rest of it, and the document says so.</summary>
    [Theory]
    [InlineData("script", "var x = 1;")]
    [InlineData("style", "p { color: red }")]
    [InlineData("noscript", "<p>Enable scripts.</p>")]
    [InlineData("template", "<p>gone</p>")]
    public void AnUnclosedElementWhoseContentIsNotRead_IsStatedAsAWarning(string element, string content)
    {
        var document = Read($"<h1>Title</h1><p>Kept.</p><{element}>{content}<h2>Lost</h2><p>lost</p>");

        Paths(document).Should().Equal("Title");
        document.Sections.Single().Text.Should().Be("Kept.");
        document.Warnings.Should().Equal($"unterminated {element} at offset 26; the rest of the document was ignored");
        Read($"<h1>Title</h1><{element}>{content}</{element}><p>Kept.</p>").Warnings.Should().BeEmpty("an element the document closes costs nothing");
    }
}
