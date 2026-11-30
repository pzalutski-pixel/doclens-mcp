using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A document doclens cannot parse is that document's failure and no other, and why a source failed
// can be read, with no absolute path in it.
public sealed class ParsingFailureTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>Markdown, except that a document with the tripwire in it makes the format throw.</summary>
    private sealed class TrippingMarkdown : IDocumentFormat
    {
        public string ContentType => "text/markdown";

        public StructuredDocument Parse(string text, CancellationToken cancellationToken) => text.Contains("TRIPWIRE", StringComparison.Ordinal)
            ? throw new InvalidOperationException("the format tripped on its input")
            : new MarkdownFormat().Parse(text, cancellationToken);
    }

    private static IDocumentFormat[] TrippingFormats() =>
        new IDocumentFormat[] { new TrippingMarkdown(), new PlainTextFormat(), new HtmlFormat() };

    private static string Compact(JToken? token)
    {
        token.Should().NotBeNull("the field is part of the answer");
        return token!.ToString(Newtonsoft.Json.Formatting.None);
    }

    private FileStream Lock(string sourceId) =>
        new(_handbook.SourcePath(sourceId), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    // ---- parsing one document never takes down the corpus -------------------

    /// <summary>
    /// A format that throws on one document fails that document the way an unreadable one is failed,
    /// the corpus answers, and the log carries the exception with its stack so a defect in doclens
    /// stays visible.
    /// </summary>
    [Fact]
    public async Task AFormatThatThrowsOnOneDocument_FailsThatDocument_AndLogsTheStack()
    {
        _handbook.WriteSource("notes/trip.md", "# Trip\n\nTRIPWIRE: this document makes the format throw.\n");
        var log = new FakeLog();
        using var service = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log, formats: TrippingFormats());

        TestCorpus.Data(await service.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        var map = TestCorpus.ToJObject(await service.MapAsync(CancellationToken.None));

        map["data"]!["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Contain("policies/access.md", "the rest of the corpus answers");
        map["meta"]!["reasons"]!.Values<string>().Should().Equal(
            "corpus-wide: 1 source could not be parsed; it is read again when it changes, when doclens is upgraded, or with load_corpus force: notes/trip.md");
        service.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'notes/trip.md'").Should().Be(
            "could not be parsed: InvalidOperationException: the format tripped on its input");
        var error = log.Lines.Where(l => l.StartsWith("Error: ", StringComparison.Ordinal)).ToList();
        error.Should().HaveCount(1, "the load read it and failed; a document that could not be parsed is read again only "
            + "when its signal moves, so the call neither reads it nor logs it again");
        error[0].Should().StartWith("Error: sync: could not parse notes/trip.md: System.InvalidOperationException: the format tripped on its input")
            .And.Contain("   at ", "the stack is logged, so a defect in a format is not mistaken for a bad document");

        var document = TestCorpus.Data(await service.GetAsync("notes/trip.md", null, CancellationToken.None));
        Compact(document["failure"]!).Should().Be(Compact(JObject.FromObject(new
        {
            stage = "parse",
            exception = "InvalidOperationException",
            message = "the format tripped on its input"
        })));
    }

    // ---- a source's failure can be read -------------------------------------

    /// <summary>
    /// Why a source failed is shown by get, with the corpus's absolute root reduced to the source id
    /// and a URL's userinfo redacted: the message is read by whoever reads the answer.
    /// </summary>
    [Fact]
    public async Task AFailedSource_IsShownByGet_WithNoAbsolutePathOrUserinfo()
    {
        var absolute = _handbook.SourcePath("policies/access.md");
        var failing = new FakeConnector(_handbook.Root)
        {
            FailingFetchId = "policies/access.md",
            FetchFailure = () => new IOException($"Could not read '{absolute}' after asking https://me:s3cret@10.0.0.7/policies/access.md")
        };
        using var service = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, connectorFactory: _ => failing);
        TestCorpus.Data(await service.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        const string Reduced = "Could not read 'policies/access.md' after asking https://***@10.0.0.7/policies/access.md";
        var document = TestCorpus.Data(await service.GetAsync("policies/access.md", null, CancellationToken.None));
        Compact(document["failure"]!).Should().Be(Compact(JObject.FromObject(new { stage = "read", exception = "IOException", message = Reduced })));

        document["failure"]!["message"]!.Value<string>().Should().NotContain(Path.GetFullPath(_handbook.Root), "no absolute path of the corpus appears")
            .And.NotContain(Path.GetFullPath(_handbook.Root).Replace('\\', '/'))
            .And.NotContain("s3cret", "a URL's userinfo is never shown");
        TestCorpus.Data(await service.GetAsync("runbooks/staging.md", null, CancellationToken.None))["failure"]!.Type
            .Should().Be(JTokenType.Null, "a source that was read carries no failure");
    }

    /// <summary>The real thing on this machine: a file held open, whose message names its absolute path.</summary>
    [Fact]
    public async Task ALockedFilesMessage_IsStoredWithTheSourceIdInPlaceOfItsPath()
    {
        using var service = await _handbook.LoadedAsync();
        _handbook.WriteSource("policies/access.md", _handbook.ReadSource("policies/access.md") + "\nOne more line.\n");

        string osMessage;
        using (Lock("policies/access.md"))
        {
            await service.MapAsync(CancellationToken.None);
            // What this platform says about the same lock, read the same way the connector reads the file.
            var again = () => File.ReadAllBytes(_handbook.SourcePath("policies/access.md"));
            osMessage = again.Should().Throw<IOException>().Which.Message;
        }

        var failure = service.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'policies/access.md'")!;
        var absolute = Path.GetFullPath(_handbook.SourcePath("policies/access.md"));
        osMessage.Should().Contain(absolute, "the platform names the file by its absolute path, which is what is reduced");
        failure.Should().Be("IOException: " + osMessage.Replace(absolute, "policies/access.md", StringComparison.Ordinal),
            "the stored message is the platform's, word for word, with the file's absolute path replaced by its source id");
    }
}
