using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// What doclens says about a sync, and how it stamps it. The log is injected
/// (there is no static logger), so every line here is one a run actually
/// wrote — read back from a <see cref="FakeLog"/> or from the writer
/// <see cref="StderrLog"/> was handed.
/// </summary>
public sealed class LoggingTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    // ---- StderrLog: the stamp and the floor --------------------------------

    [Fact]
    public void StderrLog_StampsEveryLineWithTheOneUtcTimestampSpelling()
    {
        var writer = new StringWriter();
        var log = new StderrLog("Information", () => TestCorpus.FixedNow, writer);

        log.Info("corpus loaded");

        writer.ToString().TrimEnd('\r', '\n').Should().Be("[2026-09-18T12:00:00.000Z] [Information] corpus loaded",
            "a log line carries the same UTC millisecond stamp the index writes, so the two can be read together");
    }

    [Fact]
    public void StderrLog_WritesNothingBelowTheConfiguredFloor()
    {
        var writer = new StringWriter();
        var log = new StderrLog("Warning", () => TestCorpus.FixedNow, writer);

        log.IsEnabled(LogLevel.Information).Should().BeFalse("DOCLENS_LOG_LEVEL=Warning is a floor");
        log.Info("chatter");
        writer.ToString().Should().BeEmpty();

        log.IsEnabled(LogLevel.Error).Should().BeTrue();
        log.Error("the disk is gone");
        writer.ToString().TrimEnd('\r', '\n').Should().Be("[2026-09-18T12:00:00.000Z] [Error] the disk is gone");
    }

    /// <summary>
    /// The redaction is applied by the writer, not the call site: a writer that applied nothing would
    /// let every call site that forgot to redact put a credential in a log file. This drives StderrLog
    /// itself, through a writer and no fake log, at every severity it publishes.
    /// </summary>
    [Fact]
    public void StderrLog_RedactsUserinfoAtEveryLevel_WhateverTheCallSiteDid()
    {
        var writer = new StringWriter();
        var log = new StderrLog("Trace", () => TestCorpus.FixedNow, writer);
        const string raw = "reading https://u:p@localhost:8090/x now";

        log.Debug(raw);
        log.Info(raw);
        log.Warn(raw);
        log.Error(raw);

        var written = writer.ToString();
        written.Should().NotContain("u:p@", "the one place that can never forget is the writer");
        written.Should().NotContain("https://u:p", "nothing reaches stderr with a credential in it");
        written.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Should().Equal(
            new[] { "Debug", "Information", "Warning", "Error" }.Select(level =>
                $"[2026-09-18T12:00:00.000Z] [{level}] reading https://***@localhost:8090/x now"),
            "every level the log publishes is written, and redacted");
    }

    /// <summary>A call site that redacts already is unharmed: redacting twice is redacting once.</summary>
    [Fact]
    public void StderrLog_LeavesAnAlreadyRedactedLineAlone()
    {
        var writer = new StringWriter();
        new StderrLog("Information", () => TestCorpus.FixedNow, writer)
            .Info(LogText.Redact("Auto-loading corpus: https://me:SITE-secret@docs.example.com/docs/handbook"));

        writer.ToString().Trim().Should().Be(
            "[2026-09-18T12:00:00.000Z] [Information] Auto-loading corpus: https://***@docs.example.com/docs/handbook");
    }

    // ---- what a log line may carry -----------------------------------------

    /// <summary>
    /// Userinfo is not the only place a credential is written down. A URL
    /// written as <c>https://host/v1?api_key=…</c> is logged whole when a
    /// request to it fails, and an exception message carries the URL it
    /// failed on; unredacted, a secret in a query parameter would reach stderr
    /// exactly as it was typed. The name stays readable and the value does not, so a log
    /// still says which setting was in play.
    /// </summary>
    [Theory]
    [InlineData("the request returned 401 from https://api.example.com/v1?api_key=sk-secret123",
        "the request returned 401 from https://api.example.com/v1?api_key=***")]
    [InlineData("the site returned 400 for https://docs.example.com/x?q=a&token=t0ps3cret&limit=100",
        "the site returned 400 for https://docs.example.com/x?q=a&token=***&limit=100")]
    [InlineData("https://h/x?access_token=abc&password=hunter2&key=kkk",
        "https://h/x?access_token=***&password=***&key=***")]
    [InlineData("https://u:p@h/x?api_key=sk-1", "https://***@h/x?api_key=***")]
    public void ASecretInAQueryParameter_IsReplacedToo(string raw, string expected)
    {
        LogText.Redact(raw).Should().Be(expected);
    }

    /// <summary>
    /// And nothing else is. A request to a site carries ordinary parameters
    /// such as <c>?keys=handbook&amp;limit=100</c>: a rule that ate those would make
    /// every logged URL unreadable to catch nothing.
    /// </summary>
    [Fact]
    public void AnOrdinaryQueryParameter_IsLeftAlone()
    {
        LogText.Redact("GET https://docs.example.com/api/pages?keys=handbook&limit=100")
            .Should().Be("GET https://docs.example.com/api/pages?keys=handbook&limit=100");
        LogText.Redact("https://h/x?monkey=12&turkey=3&keys=handbook").Should().Be("https://h/x?monkey=12&turkey=3&keys=handbook",
            "the name has to be the whole parameter, not the end or the start of a longer one");
    }

    /// <summary>
    /// A remote corpus path is a URL somebody typed, and somebody who types one
    /// types the API token into its userinfo. The scheme and the host stay
    /// readable, because a log that cannot say which site is not a log.
    /// </summary>
    [Fact]
    public void AUrlsUserinfo_IsReplacedBeforeAnythingIsWritten()
    {
        LogText.Redact("https://me@docs.example.com/docs/handbook")
            .Should().Be("https://***@docs.example.com/docs/handbook");
        LogText.Redact("https://me%40example.org:SITE3xFfGF0@docs.example.com/docs/handbook")
            .Should().Be("https://***@docs.example.com/docs/handbook");
        LogText.Redact("https://me@example.org:SITE3xFfGF0@docs.example.com/docs/handbook")
            .Should().Be("https://***@docs.example.com/docs/handbook",
                "the address people paste has an unescaped '@' in it, and stopping at the first one leaves the token");
        LogText.Redact("Auto-loading corpus: http://user:pw@localhost:8090/docs/handbook")
            .Should().Be("Auto-loading corpus: http://***@localhost:8090/docs/handbook");

        LogText.Redact("C:/docs/decisions").Should().Be("C:/docs/decisions", "a directory is not a URL");
        LogText.Redact("https://docs.example.com/docs/handbook")
            .Should().Be("https://docs.example.com/docs/handbook", "there was nothing to redact");
        LogText.Redact("mailto:me@example.org").Should().Be("mailto:me@example.org",
            "an address in prose is not credentials in a URL authority");
    }

    [Fact]
    public void ATracedLine_IsCutToTwoHundredCharactersAndSaysHowLongItWas()
    {
        LogText.MaxTracedLength.Should().Be(200);

        var listRequest = TestCorpus.Compact("{'jsonrpc':'2.0','id':1,'method':'tools/list'}");
        LogText.Trace(listRequest).Should().Be(listRequest, "a short line is worth all of itself");

        var head = TestCorpus.Compact(
            "{'jsonrpc':'2.0','id':2,'method':'tools/call','params':{'name':'search','arguments':{'query':'");
        var payload = head + new string('x', 400) + "'}}}";
        var traced = LogText.Trace(payload);
        traced.Should().StartWith(head[..60]);
        traced.Should().Be(payload[..200] + $" ... ({payload.Length} chars)");
        traced.Should().NotContain(new string('x', 250), "a long argument belongs to the call, not to stderr");
    }

    // ---- the server and the transport --------------------------------------

    /// <summary>
    /// The startup line names the corpus so an operator can see which one was
    /// loaded, and names nothing that would let them log in to it.
    /// </summary>
    [Fact]
    public async Task AutoLoad_LogsTheCorpusPathWithTheCredentialRemoved()
    {
        var remote = "https://me@example.org:SITE-secret@docs.example.com/docs/handbook";
        var log = new FakeLog();
        var config = _corpus.Config with { CorpusPath = remote };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        var server = Composition.ServerForTests(config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet, log: log);

        await server.AutoLoadCorpusAsync(CancellationToken.None);

        log.Lines[0].Should().Be("Information: Auto-loading corpus: https://***@docs.example.com/docs/handbook");
        string.Join(" ", log.Lines).Should().NotContain("SITE-secret",
            "an API token in a corpus URL must never reach stderr");
    }

    /// <summary>
    /// A request line is the caller's payload. It is traced only when somebody
    /// turned Debug on — Information never carries one — and even then only the
    /// first 200 characters of it, redacted.
    /// </summary>
    [Fact]
    public async Task ARequestLine_IsTracedAtDebugOnly_Redacted_AndCutToTwoHundred()
    {
        var load = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"load_corpus","arguments":{"corpusPath":"https://me:SITE-secret@docs.example.com/docs/handbook"}}}""";

        var quiet = new FakeLog { Floor = LogLevel.Information };
        await new StdioTransport(quiet).RunAsync(new StringReader(load + "\n"), new StringWriter(),
            _ => Task.FromResult<object?>(null), CancellationToken.None);
        quiet.Lines.Should().ContainSingle("a request line is never written at Information, whatever is in it")
            .Which.Should().Be("Information: Received EOF on stdin, shutting down");

        var tracing = new FakeLog { Floor = LogLevel.Debug };
        await new StdioTransport(tracing).RunAsync(new StringReader(load + "\n"), new StringWriter(),
            _ => Task.FromResult<object?>(null), CancellationToken.None);

        tracing.Lines.Should().HaveCount(2);
        tracing.Lines[0].Should().Be("Debug: Received request: " + LogText.Trace(load));
        tracing.Lines[0].Should().NotContain("SITE-secret", "the token was inside the request, not only in the config");
        tracing.Lines[0].Should().Contain("\"corpusPath\":\"https://***@docs.example.com/docs/handbook\"",
            "the path is still readable; only the credential is gone");
        tracing.Lines[1].Should().Be("Information: Received EOF on stdin, shutting down");
    }

    [Fact]
    public async Task AResponseLine_IsTracedTheSameWay()
    {
        var log = new FakeLog { Floor = LogLevel.Debug };
        var reply = new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = 1, ["result"] = new string('r', 500) };

        await new StdioTransport(log).RunAsync(
            new StringReader("""{"jsonrpc":"2.0","id":1,"method":"ping"}""" + "\n"),
            new StringWriter(), _ => Task.FromResult<object?>(reply), CancellationToken.None);

        var sent = log.Lines.Single(l => l.StartsWith("Debug: Sent response:", StringComparison.Ordinal));
        sent.Should().EndWith(" chars)", "a long response is cut, like a long request");
        sent.Length.Should().Be(238,
            "'Debug: Sent response: ' is 22, the cut body is LogText.MaxTracedLength, and ' ... (536 chars)' is 16");
        LogText.MaxTracedLength.Should().Be(200);
    }

    /// <summary>
    /// Storage may depend on Domain alone, so CorpusStore states why it discarded an index and the
    /// catalog that opened it writes it: an index is a cache, rebuilt rather than repaired, and the
    /// one line that says so names the file and the reason. Without it, nobody would know their index
    /// had been rebuilt.
    /// </summary>
    [Fact]
    public async Task ARebuiltIndex_IsOneInformationLineFromTheCatalog()
    {
        using (var first = new TestTools(_corpus.Config, () => TestCorpus.FixedNow))
        {
            await first.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var file = DataDirectory.IndexFile(DataDirectory.Resolve(_corpus.Config.DataDir),
            DataDirectory.CorpusIdFor(Path.GetFullPath(_corpus.Root)), _corpus.Config.Build, PieceSizing.Approximate.Cut);
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection(
                   new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ConnectionString))
        {
            raw.Open();
            using var drop = raw.CreateCommand();
            drop.CommandText = "DROP TABLE units";
            drop.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var log = new FakeLog();
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, log: log);
        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        log.Lines.Should().ContainSingle(l => l.StartsWith("Information: index: ", StringComparison.Ordinal))
            .Which.Should().Be($"Information: index: {file.Replace('\\', '/')} was discarded and is rebuilt from the sources: "
                + "it is missing table(s) units");
        log.Lines.Should().NotContain(l => l.StartsWith("Warning: ", StringComparison.Ordinal),
            "a cache that is rebuilt is not something anybody has to act on");
    }

    // ---- the ingestion pipeline: one line per changed source, one summary ---

    [Fact]
    public async Task Sync_LogsOneLinePerChangedSource_AndOneSummaryWithTotalsAndElapsed()
    {
        var log = new FakeLog();
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, log: log);
        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
        log.Clear();

        var text = _corpus.ReadSource("docs/scheduler.md");
        _corpus.WriteSource("docs/scheduler.md", text.Replace("at most three times", "at most five times"));
        await tools.MapAsync(CancellationToken.None);

        log.Lines.Count.Should().Be(2, "one source changed, so one source line and one summary:\n"
            + string.Join("\n", log.Lines));
        log.Lines[0].Should().Be(
            "Information: sync: changed docs/scheduler.md (units: 0 added, 1 changed, 0 renamed, 0 removed, 0 revived)");
        log.Lines[1].Should().StartWith(
            "Information: sync: 4 sources checked, 1 fetched, 3 skipped, 0 unchanged; "
            + "0 added, 1 changed, 0 removed; "
            + "units: 0 added, 1 changed, 0 renamed, 0 removed, 0 revived, 9 skipped; ");
        log.Lines[1].Should().EndWith(" ms", "the summary ends with how long the sync took");
    }

    [Fact]
    public async Task InitialLoad_LogsOneLinePerAddedSource_AndTheSummary()
    {
        var log = new FakeLog();
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, log: log);

        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        log.Lines.Take(4).Should().Equal(
            "Information: sync: added docs/history.md (units: 2 added, 0 changed, 0 renamed, 0 removed, 0 revived)",
            "Information: sync: added docs/scheduler.md (units: 4 added, 0 changed, 0 renamed, 0 removed, 0 revived)",
            "Information: sync: added docs/workers.md (units: 3 added, 0 changed, 0 renamed, 0 removed, 0 revived)",
            "Information: sync: added notes/glossary.md (units: 1 added, 0 changed, 0 renamed, 0 removed, 0 revived)");
        log.Lines.Count.Should().Be(5, "four sources and one summary");
        log.Lines[4].Should().StartWith("Information: sync: 4 sources checked, 4 fetched, 0 skipped, 0 unchanged; "
            + "4 added, 0 changed, 0 removed; ");
    }

    [Fact]
    public async Task ASourceThatCannotBeFetched_IsLoggedWithItsIdAndTheExceptionType()
    {
        var log = new FakeLog();
        var connector = new FakeConnector(_corpus.Root)
        {
            FailingFetchId = "docs/scheduler.md",
            FetchFailure = () => new IOException("disk gone"),
        };
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, _ => connector, log: log);

        // One source that cannot be read degrades that source, not the load.
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        log.Lines.Should().Contain("Warning: sync: could not read docs/scheduler.md (IOException); "
            + "what the index holds for it is kept, and it is read again on the next sync",
            "the operator needs the source that broke and what broke it:\n" + string.Join("\n", log.Lines));
    }
}
