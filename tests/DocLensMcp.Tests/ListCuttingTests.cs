using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// List items are where pieces are cut, as paragraphs are: Markdown's numbered and bulleted items and HTML's li, each
/// kept whole, joined with the items beside it while they fit, a piece of its own once it holds a quarter of the limit,
/// and cut only when it alone is larger than a piece may be, at its own paragraphs, nested items and sentences. A list
/// inside a code block is code. Each piece of a numbered item is labelled by the item's number and first sentence.
/// Sizes are the approximate counter's four characters a token.
/// </summary>
public sealed class ListCuttingTests
{
    private static List<Piece> Cut(StructuredDocument document, int maxTokens) =>
        new PieceCutter(new PieceSizing(new ApproximateTokenCounter(), maxTokens, null, "", "test")).Cut(document, "", CancellationToken.None);

    private static List<Piece> Markdown(string text, int maxTokens) => Cut(new MarkdownFormat().Parse(text), maxTokens);

    private static List<Piece> Html(string text, int maxTokens) => Cut(new HtmlFormat().Parse(text), maxTokens);

    private static string[] Texts(IEnumerable<Piece> pieces) => pieces.Select(p => p.Text).ToArray();

    private static string?[] Labels(IEnumerable<Piece> pieces) => pieces.Select(p => p.Place.Label).ToArray();

    /// <summary>A section's pieces, each after the whitespace that separated it from the one before, read back as the section.</summary>
    private static string Joined(IEnumerable<Piece> pieces) => string.Concat(pieces.Select(p => p.Place.Joint + p.Text));

    /// <summary>The document's items, each with how many others it is nested in and its number.</summary>
    private static (string Text, int Depth, int? Number)[] Items(StructuredDocument document)
    {
        IEnumerable<(string, int, int?)> Nested(IEnumerable<BlockNode> blocks, int depth) => blocks.SelectMany(b =>
            b.Kind == BlockKind.Item
                ? Nested(b.Inner, depth + 1).Prepend((document.NormalizedText[b.Start..b.End], depth, b.Block.Number))
                : Nested(b.Inner, depth));
        return Nested(BlockTree.Of(document.Blocks), 0).ToArray();
    }

    /// <summary>
    /// Eight items of two sentences, seven tokens each: five fit in forty tokens and six do not, so the first piece ends
    /// with the fifth item, where a cut at sentences would have taken the sixth item's first sentence too.
    /// </summary>
    [Fact]
    public void NumberedItems_AreJoinedWhileTheyFit_AndAPieceEndsOnlyBetweenTwoItems()
    {
        var items = Enumerable.Range(1, 8).Select(n => $"{n}. Alpha beta. Gamma delta.").ToList();

        var pieces = Markdown(string.Join("\n", items), maxTokens: 40);

        Texts(pieces).Should().Equal(string.Join("\n", items.Take(5)), string.Join("\n", items.Skip(5)));
        pieces[1].Place.Joint.Should().Be("\n");
        Labels(pieces).Should().Equal("1–5. Alpha beta.", "6–8. Alpha beta.");
    }

    /// <summary>The second item holds fifteen tokens of a forty-token limit, more than a quarter, so it joins neither neighbour.</summary>
    [Fact]
    public void AnItemOfAQuarterOfTheLimit_IsAPieceOfItsOwn()
    {
        const string text = "Intro.\n\n1. Short one.\n2. This item says a good deal more than any other one does.\n3. Short three.\n4. Short four.";

        var pieces = Markdown(text, maxTokens: 40);

        Texts(pieces).Should().Equal("Intro.\n\n1. Short one.", "2. This item says a good deal more than any other one does.",
            "3. Short three.\n4. Short four.");
        Labels(pieces).Should().Equal("1. Short one.", "2. This item says a good deal more than any other one does.", "3–4. Short three.");
        Joined(pieces).Should().Be(text);
    }

    [Fact]
    public void AnItemLargerThanAPiece_IsCutAtItsSentences_AndEachOfItsPiecesCarriesItsLabel()
    {
        const string text = "7. One two three four. Five six seven eight. Nine ten.\n8. Next one.";

        var pieces = Markdown(text, maxTokens: 10);

        Texts(pieces).Should().Equal("7. One two three four.", "Five six seven eight. Nine ten.", "8. Next one.");
        Labels(pieces).Should().Equal("7. One two three four.", "7. One two three four.", "8. Next one.");
        Joined(pieces).Should().Be(text);
    }

    /// <summary>The second item fits a piece alone; read as one paragraph, its first sentence would join the first item.</summary>
    [Theory]
    [InlineData('-')]
    [InlineData('*')]
    public void BulletedItems_AreCutPointsToo_AndCarryNoLabel(char marker)
    {
        var text = $"{marker} Red.\n{marker} Green leaf here. Blue sky up there.";

        var pieces = Markdown(text, maxTokens: 10);

        Texts(pieces).Should().Equal($"{marker} Red.", $"{marker} Green leaf here. Blue sky up there.");
        Labels(pieces).Should().OnlyContain(label => label == null);
    }

    [Fact]
    public void ANestedList_StaysWithItsItem_UnlessTheItemAloneIsTooLarge()
    {
        const string text = "1. Parent item.\n   - child one\n   - child two\n2. Next item.";
        var document = new MarkdownFormat().Parse(text);

        Items(document).Should().Equal(("1. Parent item.\n   - child one\n   - child two", 0, 1), ("- child one", 1, null),
            ("- child two", 1, null), ("2. Next item.", 0, 2));
        var whole = Cut(document, PieceCutter.DefaultMaxTokens);
        Texts(whole).Should().Equal(text);
        Labels(whole).Should().Equal("1–2. Parent item.");

        // The first item is 45 characters, 12 tokens, so it is cut at its nested items.
        var cut = Cut(document, maxTokens: 10);
        Texts(cut).Should().Equal("1. Parent item.", "- child one", "- child two", "2. Next item.");
        cut.Select(p => p.Place.Joint).Should().Equal("", "\n   ", "\n   ", "\n");
        Labels(cut).Should().Equal("1. Parent item.", "1. Parent item.", "1. Parent item.", "2. Next item.");
        Joined(cut).Should().Be(text);
    }

    [Fact]
    public void HtmlListItems_AreCutPoints_NumberedAsTheyAreLaidOut()
    {
        var document = new HtmlFormat().Parse(
            "<h1>Rules</h1><ol><li>Keep it short. Always.</li><li>Name things well.</li></ol><ul><li>A bullet.</li></ul>");

        Items(document).Should().Equal(("1. Keep it short. Always.", 0, 1), ("2. Name things well.", 0, 2), ("- A bullet.", 0, null));
        var pieces = Cut(document, maxTokens: 6);
        Texts(pieces).Should().Equal("1. Keep it short.", "Always.", "2. Name things well.", "- A bullet.");
        Labels(pieces).Should().Equal("1. Keep it short.", "1. Keep it short.", "2. Name things well.", null);
    }

    /// <summary>Read as paragraphs the three would fit one piece; the first item's two paragraphs are one block, kept apart from the second.</summary>
    [Fact]
    public void AnHtmlItemOfSeveralParagraphs_IsOneBlock()
    {
        const string html = "<ol><li><p>First para.</p><p>Second para.</p></li><li><p>Other.</p></li></ol>";
        var document = new HtmlFormat().Parse(html);

        Items(document).Should().Equal(("1. First para.\n\nSecond para.", 0, 1), ("2. Other.", 0, 2));
        Texts(Html(html, maxTokens: 10)).Should().Equal("1. First para.\n\nSecond para.", "2. Other.");
    }

    [Fact]
    public void AnHtmlListNestedInAnItem_IsPartOfIt()
    {
        var document = new HtmlFormat().Parse("<ol><li>Parent<ul><li>child</li></ul></li><li>Next</li></ol>");

        Items(document).Should().Equal(("1. Parent\n- child", 0, 1), ("- child", 1, null), ("2. Next", 0, 2));
    }

    [Fact]
    public void AListInACodeBlock_IsCode_AndNoItem()
    {
        const string fence = "```\n1. one\n2. two\n```";
        var fenced = new MarkdownFormat().Parse($"# Code\n\n{fence}\n");
        var indented = new MarkdownFormat().Parse("Text.\n\n    1. one\n    2. two\n");
        var pre = new HtmlFormat().Parse("<pre><ol><li>one</li><li>two</li></ol></pre>");

        Items(fenced).Should().BeEmpty();
        Items(indented).Should().BeEmpty("an indented code block holds no items");
        Items(pre).Should().BeEmpty("a pre has no structure inside");
        var pieces = Cut(fenced, PieceCutter.DefaultMaxTokens);
        Texts(pieces).Should().Equal(fence);
        Labels(pieces).Should().Equal(new string?[] { null });
    }

    [Fact]
    public void ANumberedList_IsNumberedAsCommonMarkNumbersIt_FromItsFirstNumberOn()
    {
        Items(new MarkdownFormat().Parse("1. a\n1. b\n1. c")).Select(i => i.Number).Should().Equal(1, 2, 3);
        Items(new MarkdownFormat().Parse("135. a\n136. b")).Select(i => i.Number).Should().Equal(135, 136);
    }

    [Fact]
    public void ALabel_IsTheItemsNumberAndFirstSentence()
    {
        var pieces = Markdown("135. A behavior named like a library one. Decided: the pin decides.", PieceCutter.DefaultMaxTokens);

        Labels(pieces).Should().Equal("135. A behavior named like a library one.");
    }

    [Fact]
    public void ALongFirstSentence_IsCutAtASpaceInTheLabel_AndMarked()
    {
        var pieces = Markdown("1. Every word of this first sentence is here to make it run well past the label's length.",
            PieceCutter.DefaultMaxTokens);

        Labels(pieces).Should().Equal("1. Every word of this first sentence is here to make it run…");
    }

    [Theory]
    [InlineData("Intro text.\n\n1. One.\n2. Two.", "1–2. One.")]
    [InlineData("> 3. Quoted item here.", "3. Quoted item here.")]
    [InlineData("1. A.\n2. B.\n\nText.\n\n1. C.\n2. D.", "1–2. A.")]
    [InlineData("- Only bullets.\n- Here.", null)]
    [InlineData("No list at all.", null)]
    public void APiecesLabel_NamesTheFirstNumberedItemInIt_AndTheItemsNumberedOnFromIt(string text, string? label)
    {
        Labels(Markdown(text, PieceCutter.DefaultMaxTokens)).Should().Equal(label);
    }
}
