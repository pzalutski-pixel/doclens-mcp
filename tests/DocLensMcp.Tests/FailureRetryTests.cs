using FluentAssertions;

namespace DocLensMcp.Tests;

// A failure that belongs to a document's text is not retried on every call: a document that could
// not be parsed is read again only when its signal moves or load_corpus forces it. A document that
// could not be read (a lock, a permission, the network) is tried on every call. Each failure is
// logged once, not once per call: a parse failure as an Error line with its stack, a read failure
// as a Warning.
public sealed class FailureRetryTests : IDisposable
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

    /// <summary>What every answer says while the document waits for a reason to be read again.</summary>
    private const string Unparsed =
        "corpus-wide: 1 source could not be parsed; it is read again when it changes, when doclens is upgraded, or with load_corpus force: notes/trip.md";

    private static int Errors(FakeLog log) => log.Lines.Count(l => l.StartsWith("Error: ", StringComparison.Ordinal));

    /// <summary>
    /// The load reads the document and fails; three calls follow and none of
    /// them reads it or logs it again: one failure is one Error line with its
    /// stack, not four.
    /// </summary>
    [Fact]
    public async Task ADocumentThatCouldNotBeParsed_IsNotReadAgainUntilItsSignalMoves()
    {
        _handbook.WriteSource("notes/trip.md", "# Trip\n\nTRIPWIRE: this document makes the format throw.\n");
        var log = new FakeLog();
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log,
            formats: new IDocumentFormat[] { new TrippingMarkdown(), new PlainTextFormat(), new HtmlFormat() });
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        tools.LastSyncReport!.SourcesFailed.Should().Be(1);

        for (var call = 1; call <= 3; call++)
        {
            var meta = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None));
            meta["reasons"]!.Values<string>().Should().Equal(new[] { Unparsed },
                $"call {call} still says so");
            tools.LastSyncReport!.SourcesFailed.Should().Be(0, $"call {call} does not read it again");
            tools.LastSyncReport.SourcesSkipped.Should().Be(5);
        }
        Errors(log).Should().Be(1, "one failure, one line with its stack");

        // A new signal is a new text: it is read again, and the same failure is not logged twice.
        _handbook.WriteSource("notes/trip.md", "# Trip\n\nTRIPWIRE: still the tripwire, in other words.\n");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        tools.LastSyncReport!.SourcesFailed.Should().Be(1, "its signal moved");
        Errors(log).Should().Be(1);

        // And load_corpus with force reads it whatever its signal says.
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None, force: true));
        tools.LastSyncReport!.SourcesFailed.Should().Be(1, "force reads every source");

        _handbook.WriteSource("notes/trip.md", "# Trip\n\nNo tripwire now.\n");
        TestCorpus.Meta(await tools.MapAsync(CancellationToken.None))["reasons"]!.Should().BeEmpty("the fixed document is read");
    }

    /// <summary>
    /// A document one build could not parse is read again once by another build, since the upgrade may
    /// be the fix, and then waits for its signal again. Another build rebuilds the index and reads the
    /// document as new, so the stored signal, which names no build, must still allow that one read.
    /// </summary>
    [Fact]
    public async Task ADocumentThatCouldNotBeParsed_IsReadAgainOnce_ByAnotherBuildOfDoclens()
    {
        _handbook.WriteSource("notes/trip.md", "# Trip\n\nTRIPWIRE: this document makes the format throw.\n");
        var formats = new IDocumentFormat[] { new TrippingMarkdown(), new PlainTextFormat(), new HtmlFormat() };
        TestTools Build(string build) => new(_handbook.Config with { Build = build }, () => TestCorpus.FixedNow, formats: formats);

        using (var first = Build("1.0.0/first"))
        {
            TestCorpus.Data(await first.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
            first.LastSyncReport!.SourcesFailed.Should().Be(1);
        }
        using (var same = Build("1.0.0/first"))
        {
            TestCorpus.Data(await same.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
            same.LastSyncReport!.SourcesFailed.Should().Be(0, "the build that failed on it does not read it again");
        }
        using var upgraded = Build("1.0.1/second");
        TestCorpus.Data(await upgraded.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        upgraded.LastSyncReport!.SourcesFailed.Should().Be(1, "another build reads it again");
        TestCorpus.Meta(await upgraded.MapAsync(CancellationToken.None))["reasons"]!.Values<string>().Should().Equal(Unparsed);
        upgraded.LastSyncReport!.SourcesFailed.Should().Be(0, "once: the new build's failure is stored like the old one's");
    }

    /// <summary>
    /// A document that could not be read is tried again on every call; its
    /// failure is a property of the moment. Its Warning is written once per
    /// failure, not once per attempt: three calls against the same lock write
    /// one, not three.
    /// </summary>
    [Fact]
    public async Task ADocumentThatCouldNotBeRead_IsTriedOnEveryCall_AndItsWarningIsWrittenOnce()
    {
        var log = new FakeLog();
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        _handbook.WriteSource("policies/access.md", _handbook.ReadSource("policies/access.md") + "\nA new line.\n");
        using (new FileStream(_handbook.SourcePath("policies/access.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            for (var call = 1; call <= 3; call++)
            {
                TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
                tools.LastSyncReport!.SourcesFailed.Should().Be(1, $"call {call} tries it again");
            }
        }
        TestCorpus.Meta(await tools.MapAsync(CancellationToken.None))["reasons"]!.Should().BeEmpty("the lock is gone and the read works");
        log.Lines.Count(l => l.StartsWith("Warning: sync: could not read policies/access.md", StringComparison.Ordinal)).Should().Be(1,
            "one failure, one warning, however many calls tried it");
    }
}
