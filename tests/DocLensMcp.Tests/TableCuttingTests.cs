using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// Tables are cut between their rows, Markdown's pipe tables and HTML's alike: a table that fits stays whole, joined with
/// the text around it, and each piece of a longer one starts at a row and carries the table's header row beside its text,
/// which stays what the file holds. Only a row that alone is larger than a piece is cut. A table is one where GitHub reads
/// one. Sizes are the approximate counter's four characters a token.
/// </summary>
public sealed class TableCuttingTests
{
    private const string Header = "| Plan | Requests | Storage |";

    private static List<Piece> Cut(StructuredDocument document, int maxTokens) =>
        new PieceCutter(new PieceSizing(new ApproximateTokenCounter(), maxTokens, null, "", "test")).Cut(document, "", CancellationToken.None);

    private static StructuredDocument Markdown(string text) => new MarkdownFormat().Parse(text);

    private static StructuredDocument Html(string text) => new HtmlFormat().Parse(text);

    private static string?[] Headers(IEnumerable<Piece> pieces) => pieces.Select(p => p.Place.TableHeader).ToArray();

    private static string[] Texts(IEnumerable<Piece> pieces) => pieces.Select(p => p.Text).ToArray();

    private static string[] Rows(int count) => Enumerable.Range(1, count).Select(n => $"| plan{n} | {n * 100} | {n} GB |").ToArray();

    /// <summary>Each piece's text is the document's at its offsets and, joined, the section's, and its lines are the file's that hold it.</summary>
    private static void IsWhatTheFileHolds(string file, StructuredDocument document, IReadOnlyList<Piece> pieces)
    {
        string.Concat(pieces.Select(p => p.Place.Joint + p.Text)).Should().Be(string.Concat(document.Sections.Select(s => s.Text)));
        var lines = file.Split('\n');
        foreach (var piece in pieces)
        {
            document.NormalizedText[piece.Place.CharStart..piece.Place.CharEnd].Should().Be(piece.Text);
            var (first, last) = (piece.Place.Lines!.First, piece.Place.Lines.Last);
            string.Join('\n', lines[(first - 1)..last]).Should().Contain(piece.Text, $"lines {first} to {last} hold the piece");
        }
    }

    [Fact]
    public void ALongTable_IsCutBetweenItsRows_AndEachLaterPieceCarriesItsHeader()
    {
        var rows = Rows(40);
        var file = "Before the table.\n\n" + Header + "\n|---|---:|:--|\n" + string.Join('\n', rows) + "\n\nAfter the table.";
        var document = Markdown(file);

        var pieces = Cut(document, maxTokens: 60);

        IsWhatTheFileHolds(file, document, pieces);
        var table = pieces.Where(p => p.Text.Contains("| plan", StringComparison.Ordinal)).ToList();
        table.Should().HaveCountGreaterThan(3);
        table[0].Text.Should().StartWith(Header + "\n|---|---:|:--|\n| plan1 |", "the header is part of the piece it lies in");
        table.SelectMany(p => p.Text.Split('\n')).Where(line => line.StartsWith("| plan", StringComparison.Ordinal))
            .Should().Equal(rows, "every row is whole in one piece");
        Headers(table).Should().Equal(new string?[] { null }.Concat(Enumerable.Repeat(Header, table.Count - 1)));
        Texts(pieces.Except(table)).Should().Equal("Before the table.", "After the table.");
        Headers(pieces.Except(table)).Should().OnlyContain(h => h == null, "the text around a table is none of it");
    }

    [Fact]
    public void ATableThatFits_IsJoinedWithTheTextAroundIt_AsAnyParagraphIs()
    {
        var file = $"Before.\n\n{Header}\n|---|---|---|\n{Rows(1)[0]}\n\nAfter.";

        var pieces = Cut(Markdown(file), PieceCutter.DefaultMaxTokens);

        Texts(pieces).Should().Equal(file);
        Headers(pieces).Should().Equal(new string?[] { null });
    }

    /// <summary>A table's first row, right under a line of text, begins it there: the line stays a paragraph with it while both fit.</summary>
    [Fact]
    public void ATableRightUnderALineOfText_IsCutApartFromIt_OnlyWhenTheyDoNotFit()
    {
        var file = $"The plans are these.\n{Header}\n|---|---|---|\n" + string.Join('\n', Rows(12));
        var document = Markdown(file);

        Texts(Cut(document, PieceCutter.DefaultMaxTokens)).Should().Equal(file);
        var pieces = Cut(document, maxTokens: 40);

        IsWhatTheFileHolds(file, document, pieces);
        Texts(pieces)[0].Should().Be("The plans are these.");
        Texts(pieces)[1].Should().StartWith(Header);
        pieces.Skip(2).Should().NotBeEmpty().And.OnlyContain(p => p.Text.StartsWith("| plan", StringComparison.Ordinal) && p.Place.TableHeader == Header);
    }

    /// <summary>The second row alone holds more than a piece may, so it is cut, at its sentences, and the rows beside it are not.</summary>
    [Fact]
    public void ARowLargerThanAPiece_IsTheOnlyOneCut_AndEachOfItsPiecesCarriesTheHeader()
    {
        var sentences = Enumerable.Range(1, 6).Select(n => $"Sentence {n} says a thing.").ToList();
        var file = $"| Name | Notes |\n|---|---|\n| one | short |\n| two | {string.Join(' ', sentences)} |\n| three | short |";
        var document = Markdown(file);

        var pieces = Cut(document, maxTokens: 20);

        IsWhatTheFileHolds(file, document, pieces);
        pieces.Should().OnlyContain(p => new ApproximateTokenCounter().Count(p.Text) <= 20);
        Texts(pieces)[0].Should().Be("| Name | Notes |\n|---|---|\n| one | short |");
        Texts(pieces)[^1].Should().Be("| three | short |", "a row that fits starts a piece of its own after one that was cut");
        Texts(pieces)[1..^1].Should().HaveCountGreaterThan(1).And.OnlyContain(t => t.EndsWith('.') || t.EndsWith('|'));
        Headers(pieces).Should().Equal(new string?[] { null }.Concat(Enumerable.Repeat("| Name | Notes |", pieces.Count - 1)));
    }

    /// <summary>
    /// The header row and the delimiter row under it hold as many cells as each other: bars part cells, inside a code span
    /// too, except one after a backslash, and one at either end of a row may be left out.
    /// </summary>
    [Theory]
    [InlineData("a | b\n--- | ---\n1 | 2", "a | b", 2)]
    [InlineData("| a | b |\n| :- | -: |", "| a | b |", 1)]
    [InlineData("| a |\n| - |\n| 1 |", "| a |", 2)]
    [InlineData("| a \\| b | c |\n|---|---|\n| 1 | 2 |", "| a \\| b | c |", 2)]
    [InlineData("| `a \\| b` | c |\n|---|---|\n| 1 | 2 |", "| `a \\| b` | c |", 2)]
    [InlineData("| `a | b` | c |\n|---|---|---|\n| 1 | 2 | 3 |", "| `a | b` | c |", 2)]
    [InlineData("| a | |\n|---|---|\n| 1 |\n| 1 | 2 | 3 |\nplain", "| a | |", 4)]
    [InlineData("Text\nabove.\n| a | b |\n|---|---|\n| 1 | 2 |", "| a | b |", 2)]
    [InlineData("| a   |  b  |\n|-----|-----|\n| 1   |  2  |", "| a | b |", 2)]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |\n---", "| a | b |", 2)]
    [InlineData("> | a | b |\n> |---|---|\n> | 1 | 2 |", "| a | b |", 2)]
    public void ATable_IsReadWhereGitHubReadsOne(string text, string header, int rows)
    {
        var document = Markdown(text);

        document.Blocks.Single(b => b.Kind == BlockKind.Table).Header.Should().Be(header);
        document.TextsOf(BlockKind.Row).Should().HaveCount(rows, "the delimiter row is part of the header's");
        string.Join('\n', document.TextsOf(BlockKind.Row)).Should().Be(document.TextsOf(BlockKind.Table).Single(), "a table is its rows");
    }

    [Theory]
    [InlineData("three cells over two", "| `a | b` | c |\n|---|---|\n| 1 | 2 |")]
    [InlineData("two cells over one", "| a | b |\n|---|\n| 1 | 2 |")]
    [InlineData("no delimiter row", "| a | b |\n| 1 | 2 |")]
    [InlineData("a delimiter row that holds text", "| a | b |\n|---|-x-|\n| 1 | 2 |")]
    [InlineData("a delimiter row with no row above it", "|---|---|\n| 1 | 2 |")]
    [InlineData("a blank line under the header row", "| a | b |\n\n|---|---|\n| 1 | 2 |")]
    [InlineData("a code block", "```\n| a | b |\n|---|---|\n```")]
    [InlineData("an indented code block", "Text.\n\n    | a | b |\n    |---|---|")]
    public void WhatGitHubReadsAsNoTable_IsNone(string what, string text)
    {
        Markdown(text).Blocks.Should().NotContain(b => b.Kind == BlockKind.Table || b.Kind == BlockKind.Row, $"{what} makes no table");
    }

    [Fact]
    public void ATableInAListItem_IsCutBetweenItsRows_AndKeepsTheItemsLabelToo()
    {
        var file = "1. The plans.\n\n   " + Header + "\n   |---|---|---|\n   " + string.Join("\n   ", Rows(12)) + "\n\n   After it.\n2. Next one.";
        var document = Markdown(file);

        var pieces = Cut(document, maxTokens: 40);

        IsWhatTheFileHolds(file, document, pieces);
        var later = pieces.Where(p => p.Place.TableHeader != null).ToList();
        later.Should().HaveCountGreaterThan(1);
        later.Should().OnlyContain(p => p.Text.StartsWith("| plan", StringComparison.Ordinal) && p.Place.TableHeader == Header
            && p.Place.Label == "1. The plans.", "a piece of a table in an item is a piece of the item");
        pieces.TakeLast(2).Select(p => (p.Text, p.Place.Label, p.Place.TableHeader)).Should().Equal(
            ("   After it.", "1. The plans.", null), ("2. Next one.", "2. Next one.", null));
    }

    [Fact]
    public void ATableInABlockQuote_IsCutBetweenItsLines_AndItsHeaderLeavesTheQuotesMarkerOut()
    {
        var file = "> " + Header + "\n> |---|---|---|\n> " + string.Join("\n> ", Rows(12));
        var document = Markdown(file);

        var pieces = Cut(document, maxTokens: 40);

        IsWhatTheFileHolds(file, document, pieces);
        pieces.Skip(1).Should().NotBeEmpty().And.OnlyContain(p => p.Text.StartsWith("> | plan", StringComparison.Ordinal) && p.Place.TableHeader == Header);
    }

    /// <summary>A first row of text no reader would call column names: larger than half a piece, it would double every piece after it.</summary>
    [Fact]
    public void AHeaderLargerThanHalfAPiece_IsNotCarried()
    {
        var file = $"| {new string('h', 100)} | b |\n|---|---|\n" + string.Join('\n', Rows(12));

        var pieces = Cut(Markdown(file), maxTokens: 40);

        pieces.Should().HaveCountGreaterThan(2);
        Headers(pieces).Should().OnlyContain(h => h == null);
    }

    /// <summary>A header row left empty, as a table with no column names is written in Markdown, names nothing and is not carried.</summary>
    [Theory]
    [InlineData("| | |\n|---|---|\n")]
    [InlineData("| |\n|--|\n")]
    public void AHeaderRowOfEmptyCells_IsNoHeader(string start)
    {
        var pieces = Cut(Markdown(start + string.Join('\n', Rows(40))), maxTokens: 40);

        pieces.Should().HaveCountGreaterThan(2);
        Headers(pieces).Should().OnlyContain(h => h == null);
    }

    /// <summary>
    /// What a piece is embedded from is its document's title, its heading path and its table's header with its text, and all
    /// of it fits the model's window: the rows a piece takes make room for the header.
    /// </summary>
    [Fact]
    public void TheHeadersTokens_AreCountedInTheModelsWindow()
    {
        var counter = new WordTokenCounter();
        var file = "# Plans\n\n" + Header + "\n|---|---|---|\n" + string.Join('\n', Rows(40));
        var sizing = new PieceSizing(new ModelTokenCounter(counter), 60, counter.TokenLimit, "", "test");

        var pieces = new PieceCutter(sizing).Cut(Markdown(file), "Plans", CancellationToken.None);

        pieces.Skip(1).Should().NotBeEmpty().And.OnlyContain(p => p.Place.TableHeader == Header);
        pieces.Should().OnlyContain(p => counter.Count(EmbeddedText.Of("Plans", p.HeadingPath, p.Place.TableHeader, p.Text)) <= counter.TokenLimit);
        sizing.LimitFor("Plans", "Plans", Header).Should().BeLessThan(sizing.LimitFor("Plans", "Plans", null));
    }

    private static string HtmlRows(int count) =>
        string.Join('\n', Enumerable.Range(1, count).Select(n => $"<tr><td>plan{n}</td><td>{n * 100}</td><td>{n} GB</td></tr>"));

    /// <summary>
    /// The header is the thead's rows, or a first row of th alone. A row that starts with a th names itself, not the columns,
    /// so a table whose first row is one has no header, and neither has one without any th.
    /// </summary>
    [Theory]
    [InlineData("a thead", "<thead><tr><th>Plan</th><th>Requests</th><th>Storage</th></tr></thead>", "Plan | Requests | Storage")]
    [InlineData("a thead of td", "<thead><tr><td>Plan</td><td>Requests</td></tr></thead>", "Plan | Requests")]
    [InlineData("a thead of two rows", "<thead><tr><th>Plan</th><th colspan=2>Limits</th></tr><tr><th></th><th>Requests</th></tr></thead>", "Plan | Limits\n| Requests")]
    [InlineData("a first row of th", "<tr><th>Plan</th><th>Requests</th></tr>", "Plan | Requests")]
    [InlineData("a caption and a first row of th", "<caption>All plans</caption><tr><th>Plan</th><th>Requests</th></tr>", "Plan | Requests")]
    [InlineData("a first row that names itself", "<tr><th>Plan</th><td>free</td></tr>", null)]
    [InlineData("no th", "<tr><td>Plan</td><td>Requests</td></tr>", null)]
    public void AnHtmlTable_IsCutBetweenItsRows_AndCarriesTheHeaderItHas(string what, string start, string? header)
    {
        var document = Html($"<h1>Plans</h1>\n<p>Before the table.</p>\n<table>\n{start}\n{HtmlRows(30)}\n</table>\n<p>After the table.</p>\n");

        var pieces = Cut(document, maxTokens: 40);

        string.Concat(pieces.Select(p => p.Place.Joint + p.Text)).Should().Be(document.Sections.Single().Text);
        var later = pieces.Where(p => p.Text.StartsWith("plan", StringComparison.Ordinal)).ToList();
        later.Should().HaveCountGreaterThan(3);
        later.SelectMany(p => p.Text.Split("\n\n")).Should().OnlyContain(row => row.Split(" | ").Length == 3, "every row is whole, its cells apart");
        later.Should().OnlyContain(p => p.Place.TableHeader == header, $"the table has {what}");
        pieces.Except(later).Should().OnlyContain(p => p.Place.TableHeader == null);
        var second = later[1];
        var row = int.Parse(second.Text[4..second.Text.IndexOf(' ', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);
        var firstRow = 3 + 1 + start.Count(c => c == '\n') + 1;
        second.Place.Lines!.First.Should().Be(firstRow + row - 1, "each row stands on a line of the file");
    }

    /// <summary>A cell's paragraphs are the cell's: one ends with the cell, and two in a cell stay two.</summary>
    [Theory]
    [InlineData("<td><p>one</p></td>\n<td><p>two</p></td>", "one | two")]
    [InlineData("<td>\n  one\n</td>\n<td>\n  two\n</td>", "one | two")]
    [InlineData("<td>one</td><td></td><td>three</td>", "one | | three")]
    [InlineData("<td><p>one</p><p>more</p></td><td>two</td>", "one\n\nmore | two")]
    [InlineData("<td><ul><li>a</li><li>b</li></ul></td><td>two</td>", "- a\n- b\n\n| two")]
    public void ARowsCells_ArePartedByBars(string cells, string row)
    {
        var document = Html($"<table><tr>{cells}</tr></table>");

        document.TextsOf(BlockKind.Row).Should().Equal(row);
    }

    /// <summary>
    /// A cell that spans rows or columns leaves the places it covers empty, so each value stands under its own column's name:
    /// a row of the table has a bar for every column before its last cell. A span ends with its group of rows, one past the
    /// table's end covers nothing more, and an attribute that is no number is one.
    /// </summary>
    [Theory]
    [InlineData("a rowspan", "<tr><td rowspan=2>Linux</td><td>30</td></tr><tr><td>40</td></tr>", "Linux | 30", "| 40")]
    [InlineData("a rowspan in the middle", "<tr><td>a</td><td rowspan=2>b</td><td>c</td></tr><tr><td>d</td><td>e</td></tr>", "a | b | c", "d | | e")]
    [InlineData("a colspan", "<tr><td colspan=2>a</td><td>b</td></tr><tr><td colspan=3>all</td></tr>", "a | | b", "all")]
    [InlineData("both", "<tr><td colspan=2 rowspan=2>a</td><td>b</td></tr><tr><td>c</td></tr><tr><td>d</td><td>e</td><td>f</td></tr>", "a | | b", "| | c", "d | e | f")]
    [InlineData("two rowspans, one longer", "<tr><td rowspan=3>a</td><td rowspan=2>b</td><td>c</td></tr><tr><td>d</td></tr><tr><td>e</td></tr>", "a | b | c", "| | d", "| e")]
    [InlineData("a rowspan past the table's end", "<tr><td rowspan=9>a</td><td>b</td></tr>", "a | b")]
    [InlineData("a rowspan of 100,000", "<tr><td rowspan=100000>a</td><td>b</td></tr><tr><td>c</td></tr>", "a | b", "| c")]
    [InlineData("a rowspan of 0, to the group's end", "<tbody><tr><td rowspan=0>a</td><td>b</td></tr><tr><td>c</td></tr></tbody><tbody><tr><td>d</td><td>e</td></tr></tbody>", "a | b", "| c", "d | e")]
    [InlineData("a rowspan past its group", "<thead><tr><th rowspan=3>A</th><th>B</th></tr></thead><tbody><tr><td>c</td><td>d</td></tr></tbody>", "A | B", "c | d")]
    [InlineData("spans that are no numbers", "<tr><td rowspan=x colspan=-2>a</td><td colspan=0>b</td><td colspan=\" 2px\">c</td><td>d</td></tr><tr><td>e</td></tr>", "a | b | c | | d", "e")]
    [InlineData("a table in a spanning cell", "<tr><td rowspan=2><table><tr><td>i</td></tr></table></td><td>a</td></tr><tr><td>b</td></tr>", "i\n\n| a", "i", "| b")]
    public void ACellThatSpans_LeavesThePlacesItCoversEmpty(string what, string rows, params string[] read)
    {
        Html($"<table>{rows}</table>").TextsOf(BlockKind.Row).Should().Equal(read, $"the table has {what}");
    }

    /// <summary>A header of two rows whose first names a column for both, as a comparison's does, still names each column.</summary>
    [Fact]
    public void AHeaderThatSpans_NamesTheColumnItStandsOver()
    {
        var document = Html("<table><thead><tr><th rowspan=2>Plan</th><th colspan=2>Limits</th></tr><tr><th>Requests</th><th>Storage</th></tr></thead>"
            + HtmlRows(30) + "</table>");

        Headers(Cut(document, maxTokens: 40)).Skip(1).Should().NotBeEmpty().And.OnlyContain(h => h == "Plan | Limits\n| Requests | Storage");
    }

    /// <summary>
    /// Spans that claim a thousand columns, in every one of a hundred thousand rows, cost the page no more than a bar for each of
    /// the hundred columns told apart, and no time that grows with what they claim.
    /// </summary>
    [Fact]
    public void SpansOfAThousandColumns_CostTheTextAHundredBarsARow()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var document = Html("<table><tr><td colspan=1000 rowspan=65534>a</td></tr>" + string.Concat(Enumerable.Repeat("<tr><td colspan=1000 rowspan=9>b<td>c", 20_000)) + "</table>");

        document.TextsOf(BlockKind.Row).Skip(1).Should().HaveCount(20_000).And.OnlyContain(row => row.Count(c => c == '|') == HtmlColumns.Max + 1);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
    }

    /// <summary>An empty row, as pages use for space, is nothing.</summary>
    [Fact]
    public void ARowOfEmptyCells_IsNoText()
    {
        Html("<table><tr><td>a</td><td>b</td></tr><tr><td> </td><td></td></tr><tr><td>c</td><td>d</td></tr></table>")
            .Sections.Single().Text.Should().Be("a | b\n\nc | d");
    }

    /// <summary>A table in a cell is a table of its own in the row: its later pieces carry its header, and the outer table's others the outer one's.</summary>
    [Fact]
    public void ATableNestedInACell_CarriesItsOwnHeader()
    {
        var document = Html("<table><tr><th>Region</th><th>Plans</th></tr>"
            + $"<tr><td>North</td><td><table><tr><th>Plan</th><th>Requests</th><th>Storage</th></tr>{HtmlRows(12)}</table></td></tr>"
            + "<tr><td>South</td><td>none</td></tr></table>");

        var pieces = Cut(document, maxTokens: 20);

        pieces.Where(p => p.Text.StartsWith("plan", StringComparison.Ordinal)).Should().HaveCountGreaterThan(2)
            .And.OnlyContain(p => p.Place.TableHeader == "Plan | Requests | Storage");
        pieces.Single(p => p.Text.Contains("South", StringComparison.Ordinal)).Place.TableHeader.Should().Be("Region | Plans");
    }

    /// <summary>A table that holds headings lays out the page: its sections are cut as any are, and no cell of its first row heads them.</summary>
    [Fact]
    public void ATableThatHoldsAHeading_LaysOutThePage_AndIsNone()
    {
        var document = Html($"<table><tr><th>Site</th></tr><tr><td><h1>Guide</h1><p>{string.Join(' ', Enumerable.Repeat("A sentence here.", 20))}</p></td></tr></table>");

        document.Blocks.Should().BeEmpty();
        document.Sections.Select(s => s.HeadingPath).Should().Equal("", "Guide");
        Headers(Cut(document, maxTokens: 20)).Should().OnlyContain(h => h == null);
    }

    /// <summary>
    /// A definition list's term and its definitions are one item, so a cut falls between terms and never parts one from
    /// what it means; several terms may share a definition, and one may have several.
    /// </summary>
    [Fact]
    public void ADefinitionListsTerm_StaysWithItsDefinitions()
    {
        var document = Html("<dl><dt>-q</dt><dt>--quiet</dt><dd><p>Print nothing.</p></dd>\n<dt>-v</dt><dd>Print more.</dd><dd>Print it twice.</dd></dl><p>After.</p>");

        document.TextsOf(BlockKind.Item).Should().Equal("-q\n--quiet\nPrint nothing.", "-v\nPrint more.\nPrint it twice.");
        Texts(Cut(document, maxTokens: 9)).Should().Equal("-q\n--quiet\nPrint nothing.", "-v\nPrint more.\nPrint it twice.", "After.");
    }
}
