using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// What the server does with a setting it cannot read, and what it closes when
/// the client goes away. Neither happens silently: a value that fails to parse
/// never falls back with nobody told, and the open corpus is closed rather than
/// left to process exit.
/// </summary>
public sealed class ConfigurationAndShutdownTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    // ---- settings are read the way they are documented ---------------------

    private static DocLensConfig ReadSettings(params (string Name, string Value)[] settings)
    {
        var environment = settings.ToDictionary(s => s.Name, s => s.Value, StringComparer.Ordinal);
        return DocLensConfig.Read(name => environment.TryGetValue(name, out var value) ? value : null);
    }

    /// <summary>
    /// DOCLENS_LOG_LEVEL=debug writes debug lines with no warning. The configuration matches the
    /// word without case, so the stderr log must too; otherwise it falls back to Information and
    /// the setting is neither honoured nor refused.
    /// </summary>
    [Fact]
    public void ALowercaseLogLevel_IsTheLevelItNames_AndDebugLinesAreWritten()
    {
        var config = ReadSettings(("DOCLENS_LOG_LEVEL", "debug"));
        var output = new StringWriter();
        var log = new StderrLog(config.LogLevel, () => TestCorpus.FixedNow, output);

        log.Debug("a debug line");

        config.ConfigWarnings.Should().BeEmpty("debug is one of the documented levels");
        config.LogLevel.Should().Be("Debug", "the level is normalized to the name it matched");
        log.IsEnabled(LogLevel.Debug).Should().BeTrue();
        output.ToString().Should().Be("[2026-09-18T12:00:00.000Z] [Debug] a debug line" + Environment.NewLine);
    }

    /// <summary>
    /// A setting that does not change what the corpus contains cannot make an
    /// answer about the corpus incomplete. The warning is stated where settings
    /// are reported — the log at startup and health_check — and nowhere else.
    /// </summary>
    [Fact]
    public async Task AWarningAboutASettingThatDoesNotShapeTheCorpus_DoesNotDowngradeAnAnswer()
    {
        var config = ReadSettings(("DOCLENS_TIMEOUT_SECONDS", "abc")) with { DataDir = _corpus.DataDir };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        var meta = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None));
        var health = TestCorpus.Meta(await tools.GetHealthCheckAsync(CancellationToken.None));

        meta["completeness"]!.Value<string>().Should().Be("complete");
        meta["reasons"]!.Should().BeEmpty();
        health["reasons"]!.Values<string>().Should().Equal(
            "DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30",
            "the corpus was not verified against its sources during this query");
    }

    /// <summary>
    /// The three settings that decide which files are documents qualify every answer when one of
    /// them could not be read, and the reason says it counts against every answer: a file it left
    /// out may hold what was asked about. health_check, which reports the settings, marks that
    /// one the same way and states the others as they are.
    /// </summary>
    [Fact]
    public async Task AWarningAboutWhatTheCorpusContains_StillDowngradesEveryAnswer()
    {
        var config = ReadSettings(("DOCLENS_INCLUDE", "**/*.md,"), ("DOCLENS_TIMEOUT_SECONDS", "abc")) with { DataDir = _corpus.DataDir };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        var meta = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None));

        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Equal("corpus-wide: DOCLENS_INCLUDE='**/*.md,' has an empty entry; it was ignored");
        TestCorpus.Meta(await tools.GetHealthCheckAsync(CancellationToken.None))["reasons"]!.Values<string>().Should().StartWith(new[]
        {
            "corpus-wide: DOCLENS_INCLUDE='**/*.md,' has an empty entry; it was ignored",
            "DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30"
        });
    }

    // ---- a value that would not parse --------------------------------------

    [Fact]
    public void ATimeoutThatIsNotANumber_FallsBackAndSaysSo()
    {
        var warnings = new List<string>();

        SettingParsers.ParsePositiveInt("abc", 30, "DOCLENS_TIMEOUT_SECONDS", warnings).Should().Be(30);

        warnings.Should().Equal(new[] { "DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30" });
    }

    [Fact]
    public void ATimeoutThatIsZeroOrNegative_SaysThatInstead()
    {
        var warnings = new List<string>();

        SettingParsers.ParsePositiveInt("0", 30, "DOCLENS_TIMEOUT_SECONDS", warnings).Should().Be(30);
        SettingParsers.ParsePositiveInt("-5", 30, "DOCLENS_TIMEOUT_SECONDS", warnings).Should().Be(30);

        warnings.Should().Equal(new[]
        {
            "DOCLENS_TIMEOUT_SECONDS='0' is not a positive number; using 30",
            "DOCLENS_TIMEOUT_SECONDS='-5' is not a positive number; using 30"
        });
    }

    [Fact]
    public void AValueThatParses_WarnsAboutNothing()
    {
        var warnings = new List<string>();

        SettingParsers.ParsePositiveInt("45", 30, "DOCLENS_TIMEOUT_SECONDS", warnings).Should().Be(45);
        SettingParsers.ParsePositiveInt(null, 30, "DOCLENS_TIMEOUT_SECONDS", warnings).Should().Be(30);
        SettingParsers.ParseSyncMode("manual", warnings).Should().Be(SyncMode.Manual);
        SettingParsers.ParseSyncMode("strict", warnings).Should().Be(SyncMode.Strict);

        warnings.Should().BeEmpty("a setting that was read is a setting nobody needs to be warned about");
        SettingParsers.ParseSyncMode("Manual ", warnings).Should().Be(SyncMode.Manual);
        SettingParsers.ParseSyncMode("yes", warnings).Should().Be(SyncMode.Strict);
        warnings.Should().Equal(new[] { "DOCLENS_SYNC='yes' is not one of strict, manual; using strict" });
    }

    /// <summary>
    /// A setting read as a word warns when the word is not one it knows. It matters most for
    /// DOCLENS_ABSOLUTE_PATHS, which takes "true" where somebody may write "yes": without the
    /// warning, DOCLENS_ABSOLUTE_PATHS=yes leaves paths relative with nothing in health_check.
    /// </summary>
    [Fact]
    public void ASettingReadAsAWord_SaysSoWhenTheWordIsNotOneItKnows()
    {
        var warnings = new List<string>();

        SettingParsers.ParseBool("yes", "DOCLENS_ABSOLUTE_PATHS", warnings).Should().BeFalse();
        SettingParsers.ParseLogLevel("verbose", warnings).Should().Be("Information",
            "a word that names no level is the level the warning says is used");

        warnings.Should().Equal(new[]
        {
            "DOCLENS_ABSOLUTE_PATHS='yes' is not one of true, false, 1, 0; using false",
            "DOCLENS_LOG_LEVEL='verbose' is not one of Trace, Debug, Information, Warning, Error; using Information"
        });
    }

    [Fact]
    public void TheSameSettingsSpelledAWayTheyKnow_WarnAboutNothing()
    {
        var warnings = new List<string>();

        SettingParsers.ParseBool("TRUE", "DOCLENS_ABSOLUTE_PATHS", warnings).Should().BeTrue();
        SettingParsers.ParseBool("1", "DOCLENS_ABSOLUTE_PATHS", warnings).Should().BeTrue();
        SettingParsers.ParseBool("0", "DOCLENS_ABSOLUTE_PATHS", warnings).Should().BeFalse();
        SettingParsers.ParseBool(null, "DOCLENS_ABSOLUTE_PATHS", warnings).Should().BeFalse();
        SettingParsers.ParseLogLevel("debug", warnings).Should().Be("Debug", "matched without case and normalized");
        SettingParsers.ParseLogLevel(null, warnings).Should().Be("Information");

        warnings.Should().BeEmpty("a setting that was read is a setting nobody needs to be warned about");
    }

    /// <summary>
    /// Every parser above, wired to the config a running server holds: the tests above prove each
    /// parser, and this one proves their warnings reach the config. The settings source is passed
    /// in so tests never mutate the process environment, and follows EnvironmentConfig.Get's
    /// contract, so a blank value arrives as unset and warns about nothing.
    /// </summary>
    [Fact]
    public void ASettingsSourceFullOfBadValues_PutsOneWarningEachOnTheConfig()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOCLENS_SYNC"] = "yes",
            ["DOCLENS_TIMEOUT_SECONDS"] = "abc",
            ["DOCLENS_LOG_LEVEL"] = "verbose",
            ["DOCLENS_ABSOLUTE_PATHS"] = "on",
            ["DOCLENS_MAX_RESULTS"] = "0",
            ["DOCLENS_MAX_FILE_BYTES"] = "  ",
        };

        var config = DocLensConfig.Read(name =>
            environment.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null);

        config.ConfigWarnings.Should().Equal(new[]
        {
            "DOCLENS_SYNC='yes' is not one of strict, manual; using strict",
            "DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30",
            "DOCLENS_LOG_LEVEL='verbose' is not one of Trace, Debug, Information, Warning, Error; using Information",
            "DOCLENS_ABSOLUTE_PATHS='on' is not one of true, false, 1, 0; using false",
            "DOCLENS_MAX_RESULTS='0' is not a positive number; using 50"
        }, "one line per setting that was not read, in the order the settings are read; a blank DOCLENS_MAX_FILE_BYTES is unset, not wrong");

        // Every one of them falls back, as its warning says.
        config.Sync.Should().Be(SyncMode.Strict);
        config.TimeoutSeconds.Should().Be(30);
        config.AbsolutePaths.Should().BeFalse();
        config.MaxResults.Should().Be(50);
        config.MaxFileBytes.Should().Be(DocLensConfig.DefaultMaxFileBytes);
    }

    /// <summary>The warnings reach a person: once on stderr at startup, and in health_check's reasons.</summary>
    [Fact]
    public async Task EveryConfigWarning_IsLoggedAtStartup_AndStatedByHealthCheck()
    {
        var config = _corpus.Config with
        {
            ConfigWarnings = new[] { "DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30" }
        };
        var log = new FakeLog();
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        using var server = Composition.ServerForTests(config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet, log: log);

        await server.RunAsync(new StringReader(""), new StringWriter());

        log.Lines.Should().Contain("Warning: DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30");

        // health_check states them with no corpus and with one.
        using var withNoCorpus = new TestTools(config, () => TestCorpus.FixedNow);
        TestCorpus.Meta(await withNoCorpus.GetHealthCheckAsync(CancellationToken.None))["reasons"]!.Values<string>()
            .Should().Contain("DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30");

        using var loaded = new TestTools(config, () => TestCorpus.FixedNow);
        await loaded.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
        var meta = TestCorpus.Meta(await loaded.GetHealthCheckAsync(CancellationToken.None));
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Contain("DOCLENS_TIMEOUT_SECONDS='abc' is not a number; using 30");
    }

    // ---- what EOF closes ----------------------------------------------------

    /// <summary>A connector over the corpus that records whether it was disposed.</summary>
    private sealed class DisposeRecordingConnector : ISourceConnector
    {
        private readonly FileSystemConnector _inner;

        public DisposeRecordingConnector(string root) => _inner = new FileSystemConnector(root, TestConnectors.Settings());

        public bool Disposed { get; private set; }

        public string Name => _inner.Name;

        public Task<SourceListing> ListAsync(CancellationToken cancellationToken) => _inner.ListAsync(cancellationToken);

        public Task<DocumentPayload> FetchAsync(string id, CancellationToken cancellationToken) => _inner.FetchAsync(id, cancellationToken);

        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// EOF on stdin is the client saying it is gone. Everything the tools hold
    /// — the SQLite connection on the index, the connector — is released there:
    /// process exit is not a close, and the next process to open that corpus is
    /// the one that finds out.
    /// </summary>
    [Fact]
    public async Task EofOnStdin_DisposesTheToolSet_AndClosesTheCorpus()
    {
        var connector = new DisposeRecordingConnector(_corpus.Root);
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, connectorFactory: _ => connector);
        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
        tools.IsLoaded.Should().BeTrue("the corpus is open before the client goes away");

        using var server = Composition.ServerForTests(_corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);
        await server.RunAsync(new StringReader(""), new StringWriter());

        connector.Disposed.Should().BeTrue("the connector the session built is closed with the session");
        tools.IsLoaded.Should().BeFalse("the index connection is closed, not left to the garbage collector");
    }

    /// <summary>The tool set is disposed just the same when the loop ends after serving a request.</summary>
    [Fact]
    public async Task AServedRequestThenEof_StillDisposesTheToolSet()
    {
        var connector = new DisposeRecordingConnector(_corpus.Root);
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, connectorFactory: _ => connector);
        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        using var server = Composition.ServerForTests(_corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);
        var writer = new StringWriter();
        await server.RunAsync(
            new StringReader(TestCorpus.Compact("{'jsonrpc':'2.0','id':1,'method':'ping'}") + "\n"),
            writer);

        writer.ToString().Should().Contain("\"id\":1", "the request was served before the pipe closed");
        connector.Disposed.Should().BeTrue();
    }

    /// <summary>
    /// A pipe that breaks is not a pipe that ended. EOF is a read that answers
    /// null; a broken pipe is a read that throws, and the next read throws the
    /// same way — so a loop that catches the failure and reads again spins at
    /// full speed for as long as the process lives, with the client gone, the
    /// index still open and locked, and nothing ever disposed. The first read
    /// that fails is the last one.
    /// </summary>
    [Fact]
    public async Task AStdinReadThatFails_EndsTheLoop_AndClosesTheCorpus()
    {
        var connector = new DisposeRecordingConnector(_corpus.Root);
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, connectorFactory: _ => connector);
        await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        using var server = Composition.ServerForTests(_corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);
        var reader = new BrokenPipe(failures: 3);
        await server.RunAsync(reader, new StringWriter());

        reader.Reads.Should().Be(1, "reading a broken pipe again only breaks again; the loop stops at the first failure");
        connector.Disposed.Should().BeTrue("everything the tools hold is closed on the way out");
        tools.IsLoaded.Should().BeFalse();
    }

    /// <summary>
    /// A stdin whose first reads throw and which reports EOF after that, so a
    /// loop that keeps reading ends the test instead of hanging it — and the
    /// read count says which of the two happened.
    /// </summary>
    private sealed class BrokenPipe : TextReader
    {
        private readonly int _failures;

        public BrokenPipe(int failures) => _failures = failures;

        public int Reads { get; private set; }

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            Reads++;
            if (Reads <= _failures)
                throw new IOException("the pipe has been ended");
            return ValueTask.FromResult<string?>(null);
        }
    }

    // ---- what load_corpus refuses ------------------------------------------

    /// <summary>
    /// The index is never kept inside the corpus. A DOCLENS_DATA_DIR pointing into the corpus is
    /// refused; otherwise the index file would be listed as a source, indexed into itself, and
    /// rewritten by every query that reads it.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(".doclens")]
    [InlineData("docs/index")]
    public async Task ADataDirectoryInsideTheCorpus_IsRefusedWithBothPathsNamed(string relative)
    {
        var dataDir = relative.Length == 0
            ? _corpus.Root
            : Path.Combine(_corpus.Root, relative.Replace('/', Path.DirectorySeparatorChar));
        using var tools = new TestTools(_corpus.Config with { DataDir = dataDir }, () => TestCorpus.FixedNow);

        var error = TestCorpus.ErrorOf(
            await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None), ErrorCodes.InvalidParameter);

        error["message"]!.Value<string>().Should().Be(
            $"The data directory must not be inside the corpus: {Path.GetFullPath(dataDir).Replace('\\', '/')} "
            + $"is inside {Path.GetFullPath(_corpus.Root).Replace('\\', '/')}");
        error["hint"]!.Value<string>().Should().Be(
            "Set DOCLENS_DATA_DIR to a directory outside the corpus, or leave it unset to use the per-OS application data directory.");
        tools.IsLoaded.Should().BeFalse("nothing is opened for a corpus doclens will not index");
    }

    /// <summary>
    /// A data directory that is a junction or symbolic link into the corpus is inside the corpus,
    /// whatever its own path says, so both paths are resolved before they are compared. The
    /// refusal names the directory as configured, since that is the string the user has to change.
    /// </summary>
    [Fact]
    public async Task ADataDirectoryLinkedIntoTheCorpus_IsRefused()
    {
        var target = Path.Combine(_corpus.Root, "index");
        Directory.CreateDirectory(target);
        var outside = Path.Combine(Path.GetTempPath(), "doclens-datadir-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outside);
        var link = Path.Combine(outside, "data");

        var problem = PlatformLinks.TryLinkDirectory(link, target);
        try
        {
            if (problem != null)
            {
                PlatformLinks.RefusedByThePlatform(problem);
                return;
            }

            using var tools = new TestTools(_corpus.Config with { DataDir = link }, () => TestCorpus.FixedNow);

            var error = TestCorpus.ErrorOf(
                await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None), ErrorCodes.InvalidParameter);

            error["message"]!.Value<string>().Should().Be(
                $"The data directory must not be inside the corpus: {Path.GetFullPath(link).Replace('\\', '/')} "
                + $"is inside {Path.GetFullPath(_corpus.Root).Replace('\\', '/')}",
                "a link into the corpus is inside the corpus, whatever its own path looks like");
            tools.IsLoaded.Should().BeFalse("nothing is opened for a corpus doclens will not index");
        }
        finally
        {
            // The link is removed as a link; deleting it recursively would take
            // the corpus directory it points at with it on some platforms.
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task ADataDirectoryBesideTheCorpus_IsFine()
    {
        var beside = _corpus.Root + "-data";
        Directory.CreateDirectory(beside);
        try
        {
            using var tools = new TestTools(_corpus.Config with { DataDir = beside }, () => TestCorpus.FixedNow);

            var data = TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

            data["indexFile"]!.Value<string>().Should().StartWith(beside.Replace('\\', '/'),
                "a directory whose name merely begins with the corpus's is not inside it");
        }
        finally
        {
            Directory.Delete(beside, recursive: true);
        }
    }

    /// <summary>
    /// "https://" reads as a corpus URL and then fails on the way to an
    /// id. That is the caller's argument, not a defect, so it is stated as one
    /// instead of surfacing as INTERNAL_ERROR with a UriFormatException in it.
    /// </summary>
    [Theory]
    [InlineData("https://")]
    [InlineData("http://")]
    [InlineData("https://:8080/docs")]
    public async Task ACorpusUrlThatIsNotAUrl_IsAnInvalidParameter(string corpusPath)
    {
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow);

        var error = TestCorpus.ErrorOf(
            await tools.LoadCorpusAsync(corpusPath, null, CancellationToken.None), ErrorCodes.InvalidParameter);

        error["message"]!.Value<string>().Should().Contain("URI",
            "the message says what could not be read, not 'Internal error'");
        error["hint"]!.Value<string>().Should().Be(
            Composition.Connectors().WhatACorpusPathMayBe);
        tools.IsLoaded.Should().BeFalse();
    }

    /// <summary>The same through the wire, where the code is what a client reads.</summary>
    [Fact]
    public async Task ACorpusUrlThatIsNotAUrl_IsInvalidParameterThroughTheWire()
    {
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow);
        using var server = Composition.ServerForTests(_corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        var inner = await new McpHarnessOps(server).CallToolAsync("load_corpus", new { corpusPath = "https://" });

        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be(ErrorCodes.InvalidParameter,
            "not INTERNAL_ERROR: the argument is what could not be used");
    }

    /// <summary>
    /// A well-formed URL is read by no connector of this build, and no setting makes one read it, so a
    /// load of one is the caller's argument refused, with what a corpus may be.
    /// </summary>
    [Fact]
    public async Task ACorpusUrl_IsAnInvalidParameter_SayingWhatACorpusMayBe()
    {
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow);
        using var server = Composition.ServerForTests(_corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        var inner = await new McpHarnessOps(server).CallToolAsync("load_corpus", new { corpusPath = "https://docs.example.com/docs/handbook" });

        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be(ErrorCodes.InvalidParameter);
        inner["error"]!["message"]!.Value<string>().Should().Be("No connector reads https://docs.example.com/docs/handbook. A corpus is a directory.");
        inner["error"]!["hint"]!.Value<string>().Should().Be(Composition.Connectors().WhatACorpusPathMayBe);
        tools.IsLoaded.Should().BeFalse();
    }
}
