using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// An HTML page's text is parted where a browser parts it: at the start and at the end of every element the HTML standard
/// displays as a block, wherever it stands, and never by an inline element. So no two words the page shows apart are read
/// as one, and none it shows whole is read as two.
/// </summary>
public sealed class HtmlTextBreaksTests
{
    private static StructuredDocument Read(string html) => new HtmlFormat().Parse(html);

    private static string Text(string html) => Read(html).NormalizedText;

    /// <summary>The words of a text, without the bullets, bars and fences the format writes around them.</summary>
    private static string[] Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsLetterOrDigit)).ToArray();

    [Theory]
    [InlineData("address")]
    [InlineData("article")]
    [InlineData("aside")]
    [InlineData("blockquote")]
    [InlineData("center")]
    [InlineData("details")]
    [InlineData("dialog")]
    [InlineData("dir")]
    [InlineData("div")]
    [InlineData("dl")]
    [InlineData("fieldset")]
    [InlineData("figure")]
    [InlineData("figcaption")]
    [InlineData("footer")]
    [InlineData("form")]
    [InlineData("h1")]
    [InlineData("h4")]
    [InlineData("header")]
    [InlineData("hgroup")]
    [InlineData("legend")]
    [InlineData("li")]
    [InlineData("listing")]
    [InlineData("main")]
    [InlineData("menu")]
    [InlineData("nav")]
    [InlineData("ol")]
    [InlineData("p")]
    [InlineData("pre")]
    [InlineData("search")]
    [InlineData("section")]
    [InlineData("summary")]
    [InlineData("ul")]
    [InlineData("xmp")]
    [InlineData("dt")]
    [InlineData("dd")]
    [InlineData("optgroup")]
    [InlineData("option")]
    [InlineData("title")]
    public void ABlock_PartsTheTextBeforeInAndAfterIt_WhereverItStands(string name)
    {
        var block = $"before<{name}>inside</{name}>after";
        foreach (var page in new[] { block, $"<b>before<{name}>inside</{name}>after</b>", $"<div>before<{name}>inside</{name}>after</div>",
                     $"<ul><li>before<{name}>inside</{name}>after</li></ul>", $"<dl><dt>before<{name}>inside</{name}>after</dl>",
                     $"<table><tr><td>before<{name}>inside</{name}>after</td></tr></table>", $"<pre>before<{name}>inside</{name}>after</pre>" })
        {
            Words(Text(page)).Where(w => w != "```").Should().Equal(new[] { "before", "inside", "after" }, $"{page} shows them apart");
        }
        var headed = Read($"<h2>before<{name}>inside</{name}>after</h2>");
        Words(headed.NormalizedText).Should().Equal(new[] { "before", "inside", "after" }, "a heading's text is parted too");
    }

    [Theory]
    [InlineData("a")]
    [InlineData("abbr")]
    [InlineData("b")]
    [InlineData("bdi")]
    [InlineData("big")]
    [InlineData("cite")]
    [InlineData("code")]
    [InlineData("data")]
    [InlineData("del")]
    [InlineData("em")]
    [InlineData("font")]
    [InlineData("i")]
    [InlineData("ins")]
    [InlineData("kbd")]
    [InlineData("label")]
    [InlineData("mark")]
    [InlineData("q")]
    [InlineData("s")]
    [InlineData("samp")]
    [InlineData("small")]
    [InlineData("span")]
    [InlineData("strong")]
    [InlineData("sub")]
    [InlineData("sup")]
    [InlineData("time")]
    [InlineData("tt")]
    [InlineData("u")]
    [InlineData("var")]
    [InlineData("my-element")]
    public void AnInlineElement_PartsNoWord_WhateverStyleItHas(string name)
    {
        Text($"be<{name}>tw</{name}>een").Should().Be("between");
        Text($"<{name} style=\"display:block\">be</{name}><{name}>tween</{name}>").Should().Be("between", "the page's own style is not read");
        Text($"<pre>be<{name}>tw</{name}>een</pre>").Should().Be("```\nbetween\n```");
        Read($"<h1>be<{name}>tw</{name}>een</h1>").Title.Should().Be("between");
    }

    [Theory]
    [InlineData("Restore it<hr>Then wait", "Restore it\n\nThen wait")]
    [InlineData("one<br>two<wbr>three", "one\ntwothree")]
    [InlineData("<div>Owner<div>Platform team</div></div>", "Owner\n\nPlatform team")]
    [InlineData("<div></div><p> </p><hr><section><div>x</div></section>", "x")]
    [InlineData("<ul>\n  <li>\n    a\n  </li>\n  <li>b\n    <ul>\n      <li>c</li>\n    </ul>\n  </li>\n</ul>", "- a\n- b\n- c")]
    [InlineData("<ul><li>a</li>stray</ul>after", "- a\nstray\n\nafter")]
    [InlineData("<ol><li><div></div>one</li><li>two<details><summary>more</summary>of it</details></li></ol>", "1. one\n2. two\n\nmore\n\nof it")]
    [InlineData("<ol><li>one<menu><li>a</li><li>b</li></menu></li><li>two</li></ol>", "1. one\n- a\n- b\n\n2. two")]
    [InlineData("<dl><dt>t</dt><dd>d<div>e</div></dd>\n<dt>u</dt>\n<dd>f</dd>stray</dl>", "t\nd\n\ne\n\nu\nf\nstray")]
    [InlineData("<pre><div>one</div><div>two</div>\n</pre>", "```\none\ntwo\n```")]
    [InlineData("<pre><table><tr><td>1</td><td>go</td></tr><tr><td>2</td><td>on</td></tr></table></pre>", "```\n1 go\n2 on\n```")]
    [InlineData("<svg><title>Flow</title><text>Client</text><text>Ser<tspan>ver</tspan></text></svg>Next", "Flow\n\nClient\n\nServer\n\nNext")]
    [InlineData("<head><title>Guide</title></head><body>Start here", "Guide\n\nStart here")]
    public void WhatStandsAroundABlock_IsAsThePageShowsIt(string html, string text) => Text(html).Should().Be(text);

    /// <summary>A heading is one line of words, so a block or a cell in it parts them by a space.</summary>
    [Fact]
    public void ABlockInAHeading_PartsItsWordsByASpace()
    {
        var document = Read("<h1><div>Set<b>ting</b> up</div><div>Linux</div></h1><p>Text.</p><h2><table><tr><td>a</td><td>b</td></tr></table></h2>");

        document.Title.Should().Be("Setting up Linux");
        document.Sections.Select(s => s.HeadingPath).Should().Equal("Setting up Linux", "Setting up Linux / a b");
        document.Blocks.Should().BeEmpty("a heading has no structure inside");
    }

    /// <summary>A cell's own blocks part its text and leave the row whole, whether they are empty, first in the cell or last.</summary>
    [Theory]
    [InlineData("<td><div></div>Ann</td><td><div></div><p>Lead</p></td><td><section>2020</section></td>", "Ann | Lead | 2020")]
    [InlineData("<td>Owner<div>Team</div></td><td>x</td>", "Owner\n\nTeam | x")]
    [InlineData("<td>a</td><td><br>b</td>", "a | b")]
    [InlineData("<td>a<hr></td><td>b</td>", "a | b")]
    public void ABlockInACell_LeavesTheRowWhole(string cells, string row) =>
        Read($"<table><tr>{cells}</tr></table>").TextsOf(BlockKind.Row).Should().Equal(row);

    /// <summary>The words of a page of blocks without a space between them are each found, and none is run into the next.</summary>
    [Fact]
    public async Task ThroughTheTools_EachWordOfAPageIsFound()
    {
        using var corpus = TestCorpus.Copy();
        corpus.WriteSource("docs/page.html", "<h1>Service</h1><div>Owner<div>Platypus team</div></div><details><summary>Rollback</summary>"
            + "<p>Call the officer.</p></details><figure><figcaption>Warning</figcaption></figure>Restore it<hr>Then wait<address>Office Nine</address>");
        using var tools = await corpus.LoadedAsync();

        foreach (var word in new[] { "owner", "platypus", "rollback", "call", "officer", "warning", "restore", "nine" })
        {
            TestCorpus.Data(await tools.SearchAsync(word, null, null, CancellationToken.None))["passages"]!.Select(p => p["key"]!.Value<string>())
                .Should().Contain("docs/page.html#Service@1", $"the page shows the word {word}");
        }
    }
}
