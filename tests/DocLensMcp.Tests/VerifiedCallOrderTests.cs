using System.Text.RegularExpressions;
using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A verified call synchronizes the sources before it answers. A clock that runs out during a parse
// is a timeout, and a call on an unchanged corpus writes only what says it verified.
public sealed class VerifiedCallOrderTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.CopyExample("handbook");

    public void Dispose() => _corpus.Dispose();

    // ---- a timeout is a timeout -----------------------------------------------

    /// <summary>
    /// Markdown, except that parsing a document containing TRIPWIRE expires the call's clock, which
    /// cancels the call's token, and then throws as a bounded regex does when it gives up.
    /// </summary>
    private sealed class ClockOutlastingMarkdown : IDocumentFormat
    {
        private readonly ManualTimeProvider _time;

        public ClockOutlastingMarkdown(ManualTimeProvider time)
        {
            _time = time;
        }

        public string ContentType => "text/markdown";

        public StructuredDocument Parse(string text, CancellationToken cancellationToken)
        {
            if (!text.Contains("TRIPWIRE", StringComparison.Ordinal))
                return new MarkdownFormat().Parse(text, cancellationToken);
            _time.Expire();
            throw new RegexMatchTimeoutException("# a", @"^(#{1,6})[ \t]+(.+?)[ \t]*#*[ \t]*$", TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>
    /// A call that times out during a parse answers TIMEOUT, not a parse failure that blames the
    /// document for the clock, and the document is not stored as failed.
    /// </summary>
    [Fact]
    public async Task ACallWhoseClockRunsOutWhileADocumentIsParsed_AnswersTimeout()
    {
        var time = new ManualTimeProvider();
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow,
            formats: new IDocumentFormat[] { new ClockOutlastingMarkdown(time), new PlainTextFormat(), new HtmlFormat() });
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        _corpus.WriteSource("notes/slow.md", "# Slow\n\nTRIPWIRE: parsing this outlives the call.\n");
        var server = Composition.ServerForTests(_corpus.Config, tools: tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(30),
            time: time);

        var inner = await new McpHarnessOps(server).CallToolAsync("map");

        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        inner["error"]!["message"]!.Value<string>().Should().Be("Tool call 'map' exceeded the 30-second timeout");
        tools.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'notes/slow.md'").Should().BeNull(
            "the document did not fail; the call ran out of time");
    }

    // ---- an unchanged corpus costs a call its stamps --------------------------

    /// <summary>
    /// On an unchanged corpus a call reads no document and rewrites no section: it touches the
    /// verification time of each source and stamps when it verified, and nothing else.
    /// </summary>
    [Fact]
    public async Task ACallOnAnUnchangedCorpus_WritesOnlyItsVerificationStamps()
    {
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        var sources = tools.Corpus.Sources.Count(Scope.Corpus);
        sources.Should().Be(4, "the handbook holds four documents");

        for (var call = 1; call <= 3; call++)
        {
            var before = tools.Store.Scalar<long>("SELECT total_changes()");
            TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
            (tools.Store.Scalar<long>("SELECT total_changes()") - before).Should().Be(sources + 1,
                "the diff touches the verification time of each source and the sync stamps when it verified");
        }
    }
}
