using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// get by lines: source:first-last, or source:line, answers the file's own lines as written now, numbered as every line
// doclens cites is (CR LF, CR and LF each end a line), up to its last line and within maxChars, with a reason when cut.
public sealed class GetLinesTests : IDisposable
{
    private const string Lines = "# Title\n\nOne.\nTwo.\n\nThree.\n";

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static Task<ToolResult> Get(TestTools tools, string key, int? maxChars = null) =>
        tools.GetAsync(key, maxChars, CancellationToken.None);

    private async Task<TestTools> LoadedAsync(string content = Lines)
    {
        _corpus.WriteSource("docs/lines.md", content);
        return await _corpus.LoadedAsync();
    }

    [Fact]
    public async Task TheFirstLine_IsTheFilesFirstLine_AsWritten()
    {
        using var tools = await LoadedAsync();

        var envelope = await Get(tools, "docs/lines.md:1");
        var data = (JObject)TestCorpus.Data(envelope);

        data.Properties().Select(p => p.Name).Should().Equal("source", "lines", "fileLines", "date", "text", "truncated");
        data["source"]!.Value<string>().Should().Be("docs/lines.md");
        (data["lines"]!["first"]!.Value<int>(), data["lines"]!["last"]!.Value<int>()).Should().Be((1, 1));
        data["fileLines"]!.Value<int>().Should().Be(6, "the line ending after the last line starts none");
        data["date"]!.Value<string>().Should().Be(
            Timestamps.Format(new DateTimeOffset(File.GetLastWriteTimeUtc(_corpus.SourcePath("docs/lines.md")), TimeSpan.Zero)));
        data["text"]!.Value<string>().Should().Be("# Title", "the line as written, its Markdown included");
        data["truncated"]!.Value<bool>().Should().BeFalse();
        TestCorpus.Meta(envelope)["completeness"]!.Value<string>().Should().Be("complete");
        TestCorpus.ToJObject(envelope)["suggestedNextTools"]!.Values<string>().Should().Equal("search", "get");
    }

    [Fact]
    public async Task ARange_IsItsLinesJoinedByLineFeeds_BlankLinesIncluded_ToTheLastLine()
    {
        using var tools = await LoadedAsync();

        TestCorpus.Data(await Get(tools, "docs/lines.md:2-4"))["text"]!.Value<string>().Should().Be("\nOne.\nTwo.");
        TestCorpus.Data(await Get(tools, "docs/lines.md:6"))["text"]!.Value<string>().Should().Be("Three.", "the last line");
        TestCorpus.Data(await Get(tools, "docs/lines.md:1-6"))["text"]!.Value<string>().Should().Be(Lines.TrimEnd('\n'));
    }

    /// <summary>A range that runs past the end stops at the last line; one that starts past it names nothing.</summary>
    [Fact]
    public async Task ARangePastTheEnd_StopsAtTheLastLine_AndOneBeyondIt_IsNotFound()
    {
        using var tools = await LoadedAsync();

        var past = TestCorpus.Data(await Get(tools, "docs/lines.md:5-99"));
        (past["lines"]!["first"]!.Value<int>(), past["lines"]!["last"]!.Value<int>()).Should().Be((5, 6));
        past["text"]!.Value<string>().Should().Be("\nThree.");
        past["truncated"]!.Value<bool>().Should().BeFalse("the file has no more lines to give");

        TestCorpus.ErrorOf(await Get(tools, "docs/lines.md:7-9"), ErrorCodes.UnitNotFound)["message"]!.Value<string>()
            .Should().Be("docs/lines.md has 6 lines; line 7 is past its end");
    }

    [Theory]
    [InlineData("docs/lines.md:0-3", "Lines 0-3 of docs/lines.md name no lines: lines count from 1, and the last is not before the first")]
    [InlineData("docs/lines.md:5-2", "Lines 5-2 of docs/lines.md name no lines: lines count from 1, and the last is not before the first")]
    public async Task ARangeThatNamesNoLines_IsAnInvalidParameter(string key, string message)
    {
        using var tools = await LoadedAsync();

        var error = TestCorpus.ErrorOf(await Get(tools, key), ErrorCodes.InvalidParameter);

        error["message"]!.Value<string>().Should().Be(message);
        error["hint"]!.Value<string>().Should().Be("A line key is a source id, a colon and the lines: docs/file.md:120-140, or docs/file.md:120 for one line.");
    }

    [Fact]
    public async Task ALineKey_OfASourceTheCorpusDoesNotHold_IsNotFound()
    {
        using var tools = await LoadedAsync();

        TestCorpus.ErrorOf(await Get(tools, "docs/nope.md:1-2"), ErrorCodes.SourceNotFound)["message"]!.Value<string>()
            .Should().Be("No source 'docs/nope.md' in the corpus");
    }

    /// <summary>
    /// CR LF, CR and LF each end a line, as the index counts them, so the lines a search cites are the lines get gives:
    /// the line endings are not part of the text, and a byte-order mark stands before the first line.
    /// </summary>
    [Fact]
    public async Task ACrLfFile_IsCountedAsTheIndexCountsIt_SoASearchsLinesAreGetsLines()
    {
        using var tools = await LoadedAsync("﻿# Crlf\r\n\r\nAlpha line.\r\nBeta line.\rGamma lantern line.\r\n");

        var whole = TestCorpus.Data(await Get(tools, "docs/lines.md:1-5"));
        whole["text"]!.Value<string>().Should().Be("# Crlf\n\nAlpha line.\nBeta line.\nGamma lantern line.");
        whole["fileLines"]!.Value<int>().Should().Be(5);

        var passage = TestCorpus.Data(await tools.SearchAsync("lantern", null, null, CancellationToken.None))["passages"]!.Single();
        var (first, last) = (passage["lines"]!["first"]!.Value<int>(), passage["lines"]!["last"]!.Value<int>());
        (first, last).Should().Be((3, 5));
        TestCorpus.Data(await Get(tools, $"docs/lines.md:{first}-{last}"))["text"]!.Value<string>()
            .Should().Be("Alpha line.\nBeta line.\nGamma lantern line.");
    }

    /// <summary>Lines longer than maxChars are cut after the last whole line that fits, and a reason says where to read on.</summary>
    [Fact]
    public async Task LinesLongerThanTheCap_AreCutAfterTheLastWholeLine_WithAReason()
    {
        using var tools = await LoadedAsync(string.Concat(Enumerable.Range(1, 100).Select(n => $"Line {n:000} {new string('x', 21)}\n")));

        var envelope = await Get(tools, "docs/lines.md:1-100", maxChars: 200);
        var data = TestCorpus.Data(envelope);
        var meta = TestCorpus.Meta(envelope);

        // Each line is 30 characters: six and their five line feeds are 185, and a seventh would pass 200.
        (data["lines"]!["first"]!.Value<int>(), data["lines"]!["last"]!.Value<int>()).Should().Be((1, 6));
        data["text"]!.Value<string>()!.Split('\n').Should().HaveCount(6).And.OnlyContain(line => line.Length == 30);
        data["truncated"]!.Value<bool>().Should().BeTrue();
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]![0]!.Value<string>().Should().Be(
            "lines 1-100 of docs/lines.md are longer than maxChars 200; the text stops after line 6; get docs/lines.md:7-100 reads on");
    }

    [Fact]
    public async Task OneLineLongerThanTheCap_IsItsStart_WithAReason()
    {
        using var tools = await LoadedAsync("# Long\n\n" + new string('y', 500) + "\n");

        var envelope = await Get(tools, "docs/lines.md:3", maxChars: 200);
        var data = TestCorpus.Data(envelope);

        data["text"]!.Value<string>().Should().Be(new string('y', 200));
        (data["lines"]!["first"]!.Value<int>(), data["lines"]!["last"]!.Value<int>()).Should().Be((3, 3));
        data["truncated"]!.Value<bool>().Should().BeTrue();
        TestCorpus.Meta(envelope)["reasons"]![0]!.Value<string>().Should().Be(
            "lines 3-3 of docs/lines.md are longer than maxChars 200; the text stops inside line 3, after 200 of its characters; "
            + "a larger maxChars reads more of it");
    }

    /// <summary>A piece key still answers the piece and a section key the section, beside the line form.</summary>
    [Fact]
    public async Task PieceAndSectionKeys_StillAnswerThePieceAndTheSection()
    {
        using var tools = await LoadedAsync();

        var piece = TestCorpus.Data(await Get(tools, "docs/lines.md#Title@1"));
        piece["key"]!.Value<string>().Should().Be("docs/lines.md#Title@1");
        piece["text"]!.Value<string>().Should().Be("One.\nTwo.\n\nThree.", "the section is short enough to be one piece");
        var section = TestCorpus.Data(await Get(tools, "docs/lines.md#Title"));
        section["key"]!.Value<string>().Should().Be("docs/lines.md#Title");
        section["pieces"]!.Value<int>().Should().Be(1);
    }
}
