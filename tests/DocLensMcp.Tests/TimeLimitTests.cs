using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace DocLensMcp.Tests;

// A time limit stops work. A document is read to at most 100,000 sections, with a format warning
// for the rest, and the call's token is checked inside parsing and inside the reconciliation of a
// document's sections. Without them, a file of headings just under 16 MiB would overrun a 60-second
// load bound.
public sealed class TimeLimitTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>Every <c># h</c> heading a file just under <paramref name="bytes"/> bytes holds.</summary>
    private static string Headings(int bytes) => new StringBuilder(bytes).Insert(0, "# h\n", (bytes / 4) - 1).ToString();

    private static async Task<ToolResult> CallAsync(TestTools tools, string name, JsonObject arguments, CallBudget budget) =>
        await tools.ToolSet.Operations.First(o => o.Definition.Name == name).ExecuteAsync(new ToolArguments(arguments, name), budget);

    // ---- the section cap ------------------------------------------------------

    [Fact]
    public void AMarkdownDocumentPastTheSectionCap_IsReadToIt_WithAFormatWarning()
    {
        var text = Headings(4 * (100_000 + 10));

        var document = new MarkdownFormat().Parse(text);

        document.Sections.Should().HaveCount(100_000);
        document.Warnings.Should().ContainSingle().Which.Should().Be(
            "the document holds more than 100000 sections; it is read to the 100000th, which ends on line 100000, and no further");
    }

    [Fact]
    public void AnHtmlDocumentPastTheSectionCap_IsReadToIt_WithAFormatWarning()
    {
        var text = new StringBuilder().Insert(0, "<h1>h</h1><p>p</p>", 100_000 + 10).ToString();

        var document = new HtmlFormat().Parse(text);

        document.Sections.Should().HaveCount(100_000);
        document.Warnings.Should().ContainSingle().Which.Should().StartWith("the document holds more than 100000 sections; it is read to the 100000th");
    }

    /// <summary>A parse under a call that has run out stops: the token is looked at inside the reading of the lines.</summary>
    [Fact]
    public void AParseUnderACallThatRanOut_Stops()
    {
        using var ended = new CancellationTokenSource();
        ended.Cancel();

        var markdown = () => new MarkdownFormat().Parse(Headings(40_000), ended.Token);
        var html = () => new HtmlFormat().Parse("<h1>h</h1><p>p</p>", ended.Token);

        markdown.Should().Throw<OperationCanceledException>();
        html.Should().Throw<OperationCanceledException>();
    }

    /// <summary>
    /// A file of headings just under 16 MiB, loaded at startup under a 60-second bound, loads to the
    /// cap with a warning saying so, and a later 3-second call over those 100,000 sections answers under
    /// its own bound. It runs on the real clock: the load takes a fraction of the bound on a Debug build,
    /// and that margin is what makes the test reliable.
    /// </summary>
    [Fact]
    public async Task ASixteenMebibyteFileOfHeadings_LoadsToTheCapInsideTheLoadBound_AndALaterCallAnswersInsideItsOwn()
    {
        File.WriteAllText(_handbook.SourcePath("headings.md"), Headings(16 * 1024 * 1024));
        var config = _handbook.Config with { CorpusPath = _handbook.Root, LoadTimeoutSeconds = 60, TimeoutSeconds = 3 };
        using var tools = new TestTools(config, time: TimeProvider.System);

        (await tools.ToolSet.AutoLoadAsync(CancellationToken.None)).Should().BeNull("the load finishes inside its bound");

        tools.Corpus.Units.LiveInSource("headings.md").Should().HaveCount(100_000);
        tools.Corpus.Sources.Find("headings.md")!.Warnings.Should().Contain("more than 100000 sections");
        _handbook.WriteSource("policies/access.md", _handbook.ReadSource("policies/access.md") + "\nOne more line.\n");
        using var budget = new CallBudget(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(60), TimeProvider.System);
        TestCorpus.Data(await CallAsync(tools, "map", new JsonObject { ["detail"] = "concise" }, budget));
        budget.WidenedBy.Should().BeNull("one changed document of a few is a call's work");
    }

    /// <summary>The hint each widening rule gives names the rule, and the numbers in it are the rules' own.</summary>
    [Fact]
    public void EachWideningRule_IsNamedByItsHint()
    {
        ToolCallDispatcher.WidenedHint(LoadsWork.MostOfTheListing).Should().Contain("more than half of the documents the listing names");
        ToolCallDispatcher.WidenedHint(LoadsWork.MoreThanACallsShare).Should().Contain($"more than {SyncDiff.CallsWork} documents");
        Enum.GetValues<LoadsWork>().Select(ToolCallDispatcher.WidenedHint).Should().OnlyHaveUniqueItems();
    }

    /// <summary>
    /// A format that parses as Markdown does and then runs the call's clock
    /// out: whatever the pipeline does next, before it commits the document,
    /// has to see the call is over.
    /// </summary>
    private sealed class ClockStoppingMarkdown : IDocumentFormat
    {
        public ManualTimeProvider? Stops { get; set; }

        public string ContentType => "text/markdown";

        public StructuredDocument Parse(string text, CancellationToken cancellationToken)
        {
            var document = new MarkdownFormat().Parse(text, cancellationToken);
            Stops?.Expire();
            return document;
        }
    }

    /// <summary>
    /// The reconciliation of a document's sections checks the call's token, so a call that runs out
    /// after the parse writes none of the document's sections rather than all of them.
    /// </summary>
    [Fact]
    public async Task ACallThatRunsOutAfterTheParse_WritesNoneOfTheDocumentsSections()
    {
        var format = new ClockStoppingMarkdown();
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow,
            formats: new IDocumentFormat[] { format, new PlainTextFormat(), new HtmlFormat() });
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        _handbook.WriteSource("notes/many.md", Headings(4 * 1000));
        var stopped = new ManualTimeProvider();
        format.Stops = stopped;

        using (var runsOut = new CallBudget(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(600), stopped))
        {
            var timedOut = () => CallAsync(tools, "map", new JsonObject(), runsOut);
            await timedOut.Should().ThrowAsync<OperationCanceledException>();
        }

        tools.Corpus.Units.LiveInSource("notes/many.md").Should().BeEmpty("the call stopped inside the reconciliation, before it committed");
    }
}
