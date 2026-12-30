using System.Globalization;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// What the filesystem connector lists, refuses and costs. A connector is where
/// doclens reads documents it did not write, so an id must
/// not escape the corpus root, a link out of the corpus must not be followed,
/// an oversized file must not be read — and every refusal must be stated,
/// because a corpus quietly missing a file looks exactly like a corpus that
/// never had one. The listing must also be cheap: it decides what changed, and
/// it runs before every single answer.
/// </summary>
public sealed class FileSystemConnectorTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private FileSystemConnector Connector(IReadOnlyList<string>? include = null, IReadOnlyList<string>? exclude = null,
        long? maxFileBytes = null) =>
        new(_corpus.Root, TestConnectors.Settings(include, exclude, maxFileBytes: maxFileBytes));

    // ---- the listing reads nothing -----------------------------------------

    /// <summary>
    /// The listing reads metadata, not content: with every corpus file held open with
    /// <c>FileShare.None</c>, any read would throw, yet the listing still returns every id.
    /// </summary>
    [Fact]
    public async Task ListAsync_OpensNoFile()
    {
        var paths = Directory.GetFiles(_corpus.Root, "*.md", SearchOption.AllDirectories);
        paths.Should().HaveCount(4, "the scheduler fixture is four Markdown files, and all four are locked");
        var locks = new List<FileStream>();
        try
        {
            foreach (var path in paths)
                locks.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None));

            // The lock is real: reading one of them now is refused.
            var read = () => File.ReadAllText(paths[0]);
            read.Should().Throw<IOException>("the exclusive lock must actually stop a read");

            var listedListing = await Connector().ListAsync(CancellationToken.None);
            var listed = listedListing.Items;

            listed.Select(l => l.Id).Should().Equal(
                "docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");
            listed.Should().HaveCount(paths.Length, "every locked file is still listed");
            listed.Should().OnlyContain(l => l.Signal.StartsWith("mtime:", StringComparison.Ordinal));
        }
        finally
        {
            foreach (var handle in locks)
                handle.Dispose();
        }
    }

    [Fact]
    public async Task Signal_ChangesOnTouchAndOnEdit()
    {
        var connector = Connector();
        var first = (await connector.ListAsync(CancellationToken.None)).Items.Single(l => l.Id == "docs/workers.md");

        // A touch: the modification time moves and the bytes do not.
        var text = _corpus.ReadSource("docs/workers.md");
        var when = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_corpus.SourcePath("docs/workers.md"), when);
        var length = new FileInfo(_corpus.SourcePath("docs/workers.md")).Length;
        var touched = (await connector.ListAsync(CancellationToken.None)).Items.Single(l => l.Id == "docs/workers.md");
        touched.Signal.Should().Be(
            "mtime:" + when.Ticks.ToString(CultureInfo.InvariantCulture)
            + ";size:" + length.ToString(CultureInfo.InvariantCulture),
            "the signal is the modification time in ticks and the size in bytes, and nothing else");
        touched.Signal.Should().NotBe(first.Signal, "the modification time is part of the signal");

        // An edit that changes the length moves the size too.
        _corpus.WriteSource("docs/workers.md", text + "\n\nOne more sentence.\n");
        var edited = (await connector.ListAsync(CancellationToken.None)).Items.Single(l => l.Id == "docs/workers.md");
        edited.Signal.Should().NotBe(touched.Signal);
        edited.Signal.Should().Contain(";size:" + new FileInfo(_corpus.SourcePath("docs/workers.md")).Length
            .ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---- what counts as a document -----------------------------------------

    [Fact]
    public async Task IncludeExcludeGlobs_SelectFiles()
    {
        _corpus.WriteSource("notes/release.txt", "Release notes\n");
        _corpus.WriteSource("notes/page.html", "<h1>Page</h1>");
        _corpus.WriteSource("vendor/copy.md", "# Vendored\n");

        var byDefaultListing = await Connector().ListAsync(CancellationToken.None);
        var byDefault = byDefaultListing.Items;
        byDefault.Select(l => l.Id).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "docs/workers.md",
            "notes/glossary.md", "notes/page.html", "notes/release.txt", "vendor/copy.md");

        var narrowedListing = await Connector(include: new[] { "docs/**/*.md" }).ListAsync(CancellationToken.None);
        var narrowed = narrowedListing.Items;
        narrowed.Select(l => l.Id).Should().Equal("docs/history.md", "docs/scheduler.md", "docs/workers.md");

        var excludedListing = await Connector(exclude: new[] { "vendor/**", "**/*.html" }).ListAsync(CancellationToken.None);
        var excluded = excludedListing.Items;
        excluded.Select(l => l.Id).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "docs/workers.md",
            "notes/glossary.md", "notes/release.txt");
    }

    [Fact]
    public async Task ExtensionsChooseTheContentType_AndAnUnknownOneIsOfferedAsBytes()
    {
        _corpus.WriteSource("notes/release.txt", "Release notes\n");
        _corpus.WriteSource("notes/page.htm", "<h1>Page</h1>");
        _corpus.WriteSource("notes/diagram.svg", "<svg/>");

        var listedListing = await Connector(include: new[] { "**/*" }).ListAsync(CancellationToken.None);
        var listed = listedListing.Items;
        var types = listed.ToDictionary(l => l.Id, l => l.ContentType, StringComparer.Ordinal);

        types["docs/scheduler.md"].Should().Be("text/markdown");
        types["notes/release.txt"].Should().Be("text/plain");
        types["notes/page.htm"].Should().Be("text/html");
        types["notes/diagram.svg"].Should().Be("application/octet-stream",
            "a file an include glob claims is listed whatever it is; the pipeline says it cannot read it");
    }

    [Fact]
    public void Globs_MatchSegmentsAndStars()
    {
        GlobMatcher.Matches("**/*.md", "a.md").Should().BeTrue("** matches no segments at all");
        GlobMatcher.Matches("**/*.md", "docs/deep/a.md").Should().BeTrue();
        GlobMatcher.Matches("docs/*.md", "docs/deep/a.md").Should().BeFalse("a single star stays in one segment");
        GlobMatcher.Matches("docs/**", "docs/deep/a.md").Should().BeTrue();
        GlobMatcher.Matches("a?c.md", "abc.md").Should().BeTrue();
        GlobMatcher.Matches("a?c.md", "ac.md").Should().BeFalse();
        GlobMatcher.MatchesAny(Array.Empty<string>(), "a.md").Should().BeFalse("no pattern claims nothing");
    }

    /// <summary>
    /// More than one <c>**</c> in a pattern, and a pattern that could be matched
    /// a great many ways. The matcher walks the segments once with a single
    /// backtrack point, so a path that gives a naive matcher an exponential
    /// number of splits to try still comes back immediately.
    /// </summary>
    [Fact]
    public void Globs_HandleSeveralDoubleStars_WithoutExponentialBacktracking()
    {
        GlobMatcher.Matches("**/a/**/b.md", "a/b.md").Should().BeTrue("both ** may match nothing");
        GlobMatcher.Matches("**/a/**/b.md", "x/y/a/z/w/b.md").Should().BeTrue();
        GlobMatcher.Matches("**/a/**/b.md", "x/y/a/z/w/c.md").Should().BeFalse();
        GlobMatcher.Matches("**/a/**/b.md", "x/y/z/b.md").Should().BeFalse("the 'a' segment has to be there");
        GlobMatcher.Matches("a/**/**/b.md", "a/b.md").Should().BeTrue("two ** in a row are still any run of segments");

        var deep = string.Join('/', Enumerable.Range(0, 60).Select(i => "d" + i.ToString(CultureInfo.InvariantCulture)))
            + "/x.md";
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        GlobMatcher.Matches("**/**/**/**/x.md", deep).Should().BeTrue();
        GlobMatcher.Matches("**/**/**/**/y.md", deep).Should().BeFalse("the miss is the expensive direction");
        stopwatch.Stop();
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(50,
            "matching is segment-wise with one backtrack point, not a search over every way to split the path");
    }

    /// <summary>
    /// A document's extension is case-insensitive on every platform. The
    /// alternative is a corpus that holds different documents on Windows and on
    /// Linux — the same folder, the same include list, a different answer —
    /// and an extension is a convention, not a name somebody chose.
    /// </summary>
    [Fact]
    public async Task AnUppercaseExtension_IsTheSameDocumentOnEveryPlatform()
    {
        GlobMatcher.Matches("**/*.md", "c.MD").Should().BeTrue("the extension is matched without regard to case");
        GlobMatcher.Matches("**/*.MD", "c.md").Should().BeTrue();
        GlobMatcher.Matches("Docs/*.md", "docs/c.md").Should().Be(OperatingSystem.IsWindows(),
            "only the extension is case-insensitive; a directory name is the file system's business");

        _corpus.WriteSource("notes/c.MD", "# Shouted\n\nStill a document.\n");
        var listedListing = await Connector().ListAsync(CancellationToken.None);
        var listed = listedListing.Items;
        listed.Select(l => l.Id).Should().Contain("notes/c.MD");
        listed.Single(l => l.Id == "notes/c.MD").ContentType.Should().Be("text/markdown");
    }

    // ---- what the user excludes, and nothing else ---------------------------

    /// <summary>
    /// No directory is skipped because of its name. A dot-directory and a tool
    /// directory are out of a corpus because the default exclude list says so,
    /// which is a sentence in the configuration a reader can change — and
    /// emptying that list puts both back. What was left out is counted, because
    /// a corpus smaller than somebody expected has exactly one likely cause.
    /// </summary>
    [Fact]
    public async Task HiddenAndToolDirectories_AreTheUsersExcludeList_AndNotACodePath()
    {
        _corpus.WriteSource(".hidden/x.md", "# Hidden\n\nStill on disk.\n");
        _corpus.WriteSource("node_modules/y.md", "# Vendored\n\nStill on disk.\n");
        _corpus.WriteSource("node_modules/pkg/z.md", "# Vendored too\n\nStill on disk.\n");

        DocLensConfig.DefaultExcludeGlobs.Should().Equal(
            "**/.*/**", "**/node_modules/**", "**/bin/**", "**/obj/**", "**/target/**",
            "**/dist/**", "**/build/**", "**/out/**");

        var byDefault = new FileSystemConnector(_corpus.Root,
            TestConnectors.Settings(exclude: DocLensConfig.DefaultExcludeGlobs));
        var listedListing = await byDefault.ListAsync(CancellationToken.None);
        var listed = listedListing.Items;
        listed.Select(l => l.Id).Should().NotContain(".hidden/x.md").And.NotContain("node_modules/y.md");
        listedListing.Excluded.Should().Be(2, "two folders were claimed whole by the exclude list, and neither was entered");
        listedListing.Warnings.Should().BeEmpty("an exclusion the user asked for is not a warning");

        // DOCLENS_EXCLUDE=none is the statement "leave nothing out". A blank value is
        // unset (the environment reader maps blank to null), so it is the default list.
        var configured = DocLensConfig.Read(name => name == "DOCLENS_EXCLUDE" ? "none" : null);
        configured.ExcludeGlobs.Should().BeEmpty("`none` excludes nothing");
        configured.ConfigWarnings.Should().BeEmpty("saying so is not a mistake to warn about");
        EnvironmentConfig.Get("DOCLENS_EXCLUDE").Should().BeNull("the suite never sets it, and a blank reads as unset");
        DocLensConfig.Read(_ => null).ExcludeGlobs.Should().Equal(DocLensConfig.DefaultExcludeGlobs,
            "an unset DOCLENS_EXCLUDE is the default list, not an empty one");
        var everything = new FileSystemConnector(_corpus.Root, TestConnectors.Settings(exclude: Array.Empty<string>()));
        var everythingListing = await everything.ListAsync(CancellationToken.None);
        everythingListing.Items.Select(l => l.Id)
            .Should().Contain(".hidden/x.md").And.Contain("node_modules/y.md");
        everythingListing.Excluded.Should().Be(0);
    }

    /// <summary>
    /// A folder is passed over whole only when an exclude glob claims everything that could be in it, so the listing holds
    /// exactly the files no exclude glob claims, as if every folder had been entered.
    /// </summary>
    [Theory]
    [InlineData("**/node_modules/**", "node_modules", true)]
    [InlineData("**/node_modules/**", "a/b/node_modules/pkg", true)]
    [InlineData("**/node_modules/**", "a/node_modules_old", false)]
    [InlineData("**/.*/**", "a/.git", true)]
    [InlineData("vendor/**", "vendor", true)]
    [InlineData("vendor/**", "a/vendor", false)]
    [InlineData("**", "a", true)]
    [InlineData("a/*/**", "a", true)]
    [InlineData("a/?/**", "a", false)]
    [InlineData("a/b*/**", "a", false)]
    [InlineData("a/*", "a", false)]
    [InlineData("**/drafts/*.md", "drafts", false)]
    [InlineData("**/a/**/old/**", "a", false)]
    public void AFolderIsPassedOver_OnlyWhenAGlobClaimsAllUnderIt(string glob, string folder, bool passedOver)
    {
        GlobMatcher.MatchesAllUnder(new[] { glob }, folder).Should().Be(passedOver);

        var claimed = new[] { "x.md", "bc/y.md", "old/deep/z.txt" }.Select(file => GlobMatcher.Matches(glob, $"{folder}/{file}"));
        if (passedOver)
            claimed.Should().OnlyContain(c => c, "nothing the glob leaves in is lost with the folder");
        else
            claimed.Should().Contain(false, "the folder holds a file the glob leaves in");
    }

    /// <summary>
    /// A path that starts with a slash is read from the corpus on every drive: Windows takes it as a path on the drive the
    /// server was started on, which may not be the corpus's.
    /// </summary>
    [Fact]
    public void ASlashFirst_IsReadFromTheCorpus_WhateverDriveTheServerWasStartedOn()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var other = Environment.CurrentDirectory[0] is 'Q' or 'q' ? "R" : "Q";
        var keys = new SourceKeyFormatter(absolutePaths: false, $@"{other}:\corpus", local: true);

        Scope.Of("/docs/a", keys.Relativize).Should().Be(new Scope("docs/a"));
        Scope.Of("/", keys.Relativize).Should().Be(Scope.Corpus);
        Scope.Of($@"{other}:\corpus\docs\a", keys.Relativize).Should().Be(new Scope("docs/a"));
    }

    /// <summary>health_check says how many entries the exclude list took out of the corpus.</summary>
    [Fact]
    public async Task HealthCheck_ReportsHowManyEntriesTheExcludeListTookOut()
    {
        _corpus.WriteSource(".hidden/x.md", "# Hidden\n\nStill on disk.\n");
        _corpus.WriteSource("node_modules/y.md", "# Vendored\n\nStill on disk.\n");

        using var service = _corpus.NewTools(path => new FileSystemConnector(path,
            TestConnectors.Settings(exclude: DocLensConfig.DefaultExcludeGlobs)));
        await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        var corpus = TestCorpus.Data(await service.GetHealthCheckAsync(CancellationToken.None))["corpus"]!;
        corpus["excludedEntries"]!.Value<int>().Should().Be(2);
        corpus["counts"]!["sources"]!.Value<int>().Should().Be(4, "the fixture's four documents and neither excluded one");
    }

    // ---- path containment ---------------------------------------------------

    [Theory]
    [InlineData("../outside.md")]
    [InlineData("docs/../../x.md")]
    public async Task AnIdThatClimbsOutOfTheCorpus_IsAnInvalidParameter(string key)
    {
        using var service = await _corpus.LoadedAsync();
        var error = TestCorpus.ErrorOf(
            await service.GetAsync(key, null, CancellationToken.None), ErrorCodes.InvalidParameter);
        error["message"]!.Value<string>().Should().Be($"A source id may not contain a '..' segment: {key}");
    }

    [Theory]
    [InlineData(@"C:\x.md", "C:/x.md")]
    [InlineData("/x.md", "x.md")]
    public async Task ARootedIdIsRelativizedAndThenNotFound(string key, string normalized)
    {
        using var service = await _corpus.LoadedAsync();
        var error = TestCorpus.ErrorOf(
            await service.GetAsync(key, null, CancellationToken.None), ErrorCodes.SourceNotFound);
        error["message"]!.Value<string>().Should().Be($"No source '{normalized}' in the corpus",
            "a path outside the corpus names no source in it");
    }

    [Fact]
    public async Task ALegitimateRelativeId_StillResolves()
    {
        using var service = await _corpus.LoadedAsync();
        var data = TestCorpus.Data(await service.GetAsync("docs/workers.md", null, CancellationToken.None));
        data["source"]!.Value<string>().Should().Be("docs/workers.md");
        data["title"]!.Value<string>().Should().Be("Workers");
    }

    [Fact]
    public void ToPath_ResolvesInsideTheRoot_AndRefusesEverythingElse()
    {
        var connector = Connector();
        connector.ToPath("docs/workers.md").Should().Be(Path.Combine(_corpus.Root, "docs", "workers.md"));
        connector.ToPath(Path.Combine(_corpus.Root, "docs", "workers.md")).Should().Be(Path.Combine(_corpus.Root, "docs", "workers.md"),
            "a full path inside the root names its own file");

        var climbing = () => connector.ToPath("../outside.md");
        climbing.Should().Throw<ArgumentException>()
            .WithMessage("A source id may not contain a '..' segment: ../outside.md");

        var rooted = () => connector.ToPath(OperatingSystem.IsWindows() ? @"C:\Windows\win.ini" : "/etc/passwd");
        rooted.Should().Throw<ArgumentException>()
            .WithMessage("A source id must resolve inside the corpus root:*");
    }

    /// <summary>
    /// A source id is resolved through ToPath on the way to the file system
    /// every time, fetch included: an id arrives from a tool argument, so the
    /// containment check cannot be something a listing did once.
    /// </summary>
    [Fact]
    public async Task FetchRechecksContainment_NotOnlyTheListing()
    {
        var act = async () => await Connector().FetchAsync("../outside.md", CancellationToken.None);
        (await act.Should().ThrowAsync<ArgumentException>())
            .WithMessage("A source id may not contain a '..' segment: ../outside.md",
                "the refusal comes from ToPath, which FetchAsync calls before it touches the file system");
    }

    // ---- links out of the corpus -------------------------------------------

    /// <summary>
    /// A junction inside the corpus that points outside it is a door into a
    /// directory nobody named: following it would index a neighbouring
    /// repository under an id that looks local, and <c>get</c> would hand that
    /// text back as if it were the corpus's own. It is skipped, and the skip is
    /// stated.
    /// </summary>
    [Fact]
    public async Task ALinkPointingOutOfTheCorpus_IsSkipped_AndSaidSo()
    {
        var outside = Path.Combine(Path.GetTempPath(), "doclens-outside-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.md"), "# Secret\n\nThe database password is hunter2.\n");

        var link = Path.Combine(_corpus.Root, "borrowed");
        var problem = PlatformLinks.TryLinkDirectory(link, outside);
        try
        {
            if (problem != null)
            {
                PlatformLinks.RefusedByThePlatform(problem);
                return;
            }

            var connector = Connector();
            var listedListing = await connector.ListAsync(CancellationToken.None);
            var listed = listedListing.Items;

            listed.Select(l => l.Id).Should().NotContain("borrowed/secret.md",
                "a file reached only through a link out of the corpus is not in the corpus");
            listed.Select(l => l.Id).Should().Contain("docs/workers.md", "the corpus itself is still listed");
            listedListing.Warnings.Should().Equal(new[] { "borrowed: link target outside the corpus, skipped" });

            // The skip is a corpus-wide reason, so no answer over this corpus is complete.
            using var service = _corpus.NewTools();
            await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);
            var meta = TestCorpus.ToJObject(await service.MapAsync(CancellationToken.None))["meta"]!;
            meta["completeness"]!.Value<string>().Should().Be("best_effort");
            meta["reasons"]!.Values<string>().Should().Contain("corpus-wide: borrowed: link target outside the corpus, skipped");
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(outside, recursive: true);
        }
    }

    /// <summary>
    /// A link that stays inside the corpus is followed. Its target is listed once, under whichever
    /// path the walk reached first, and the other path is skipped as a directory already listed; the
    /// order the file system offers the two names in is not something the test may depend on.
    /// </summary>
    [Fact]
    public async Task ALinkPointingInsideTheCorpus_IsFollowed()
    {
        var inside = Path.Combine(_corpus.Root, "vault");
        Directory.CreateDirectory(inside);
        await File.WriteAllTextAsync(Path.Combine(inside, "note.md"), "# Note\n\nAn ordinary note.\n");

        var link = Path.Combine(_corpus.Root, "shortcut");
        var problem = PlatformLinks.TryLinkDirectory(link, inside);
        try
        {
            if (problem != null)
            {
                PlatformLinks.RefusedByThePlatform(problem);
                return;
            }

            var connector = Connector();
            var listedListing = await connector.ListAsync(CancellationToken.None);
            var listed = listedListing.Items;

            var notes = listed.Select(l => l.Id)
                .Where(id => id.EndsWith("/note.md", StringComparison.Ordinal)).ToList();
            notes.Should().ContainSingle("the note is one document, whichever of its two paths was walked first");
            notes[0].Should().BeOneOf("shortcut/note.md", "vault/note.md");
            listedListing.Warnings.Should().NotContain(w => w.Contains("outside the corpus", StringComparison.Ordinal),
                "a link whose target is inside the corpus is not a door out of it");
            listedListing.Warnings.Should().ContainSingle()
                .Which.Should().EndWith("directory already listed under another path, skipped");
            listedListing.Incomplete.Should().BeFalse("nothing refused to enumerate");
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(inside, recursive: true);
        }
    }

    /// <summary>
    /// A junction to an ancestor is the walk's own path offered back to it. The
    /// real path of every directory entered is remembered, so the second way in
    /// is skipped and stated.
    /// </summary>
    [Fact]
    public async Task ALinkToADirectoryAlreadyWalked_IsNotFollowedTwice_AndSaidSo()
    {
        var link = Path.Combine(_corpus.Root, "docs", "back");
        var problem = PlatformLinks.TryLinkDirectory(link, Path.Combine(_corpus.Root, "docs"));
        try
        {
            if (problem != null)
            {
                PlatformLinks.RefusedByThePlatform(problem);
                return;
            }

            var connector = Connector();
            var listedListing = await connector.ListAsync(CancellationToken.None);
            var listed = listedListing.Items;

            listed.Select(l => l.Id).Should().Contain("docs/scheduler.md", "the corpus itself is still listed");
            listed.Select(l => l.Id).Should().NotContain(id => id.StartsWith("docs/back/", StringComparison.Ordinal),
                "docs was already being walked when the link offered it back");
            listedListing.Warnings.Should().Equal(new[] { "docs/back: directory already listed under another path, skipped" });
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
        }
    }

    /// <summary>
    /// A subdirectory the process may not read is skipped by name, and the rest of its level is still
    /// enumerated. Where the platform cannot make a directory unreadable for this user, the test
    /// asserts the platform's reason rather than passing silently.
    /// </summary>
    [Fact]
    public async Task AnUnreadableSubdirectory_IsSkippedByName_AndItsLevelKeepsGoing()
    {
        var locked = Path.Combine(_corpus.Root, "docs", "locked");
        var later = Path.Combine(_corpus.Root, "docs", "zz-later");
        Directory.CreateDirectory(locked);
        Directory.CreateDirectory(later);
        await File.WriteAllTextAsync(Path.Combine(locked, "hidden.md"), "# Hidden\n\nNot readable.\n");
        await File.WriteAllTextAsync(Path.Combine(later, "after.md"), "# After\n\nEnumerated after the locked one.\n");

        var problem = PlatformPermissions.TryDenyRead(locked);
        try
        {
            if (problem != null)
            {
                PlatformPermissions.RefusedByThePlatform(problem);
                return;
            }

            var connector = Connector();
            var listedListing = await connector.ListAsync(CancellationToken.None);
            var listed = listedListing.Items;

            listed.Select(l => l.Id).Should().NotContain("docs/locked/hidden.md");
            listed.Select(l => l.Id).Should().Contain("docs/zz-later/after.md",
                "a refused subdirectory does not take the rest of its level with it");
            listed.Select(l => l.Id).Should().Contain("docs/scheduler.md");
            listedListing.Warnings.Should().Equal(new[] { "docs/locked: directory could not be read, skipped" });
        }
        finally
        {
            PlatformPermissions.RestoreRead(locked);
            Directory.Delete(locked, recursive: true);
            Directory.Delete(later, recursive: true);
        }
    }

    /// <summary>
    /// A file past the size cap is skipped and named. The cap is a constant, so
    /// the test writes one byte past it rather than trusting a round number.
    /// </summary>
    [Fact]
    public async Task AFilePastTheSizeCap_IsSkipped_AndSaidSo()
    {
        ConnectorSettings.DefaultMaxFileBytes.Should().Be(16L * 1024 * 1024, "the cap is 16 MiB");
        var huge = Path.Combine(_corpus.Root, "docs", "huge.md");
        var size = ConnectorSettings.DefaultMaxFileBytes + 1;
        using (var stream = new FileStream(huge, FileMode.Create, FileAccess.Write))
        {
            stream.SetLength(size);
        }

        var connector = Connector();
        var listedListing = await connector.ListAsync(CancellationToken.None);
        var listed = listedListing.Items;

        listed.Select(l => l.Id).Should().NotContain("docs/huge.md");
        listed.Select(l => l.Id).Should().Contain("docs/scheduler.md", "one oversized file does not hide its neighbours");
        listedListing.Warnings.Should().Equal(new[]
        {
            $"docs/huge.md: {size} bytes is over the {ConnectorSettings.DefaultMaxFileBytes} "
            + "byte DOCLENS_MAX_FILE_BYTES limit, skipped"
        });
    }

    /// <summary>
    /// The cap is <c>DOCLENS_MAX_FILE_BYTES</c>, read by <see cref="ConnectorSettings.From"/>, so the
    /// number a user sets is the number the connector enforces and the warning quotes.
    /// </summary>
    [Fact]
    public async Task AConfiguredSizeCap_IsTheOneTheListingEnforcesAndStates()
    {
        var configured = DocLensConfig.Read(name => name == "DOCLENS_MAX_FILE_BYTES" ? "1024" : null);
        configured.MaxFileBytes.Should().Be(1024, "the setting is read in bytes");
        configured.ConfigWarnings.Should().BeEmpty("1024 is a positive number");
        ConnectorSettings.From(configured, NullLog.Instance).MaxFileBytes
            .Should().Be(1024, "the connector is given the configured cap, not the default");

        var big = Path.Combine(_corpus.Root, "docs", "two-kib.md");
        await File.WriteAllTextAsync(big, "# Two KiB\n\n" + new string('x', 2048) + "\n");
        new FileInfo(big).Length.Should().BeGreaterThan(2048, "the file is past a one-kibibyte cap");

        var connector = Connector(maxFileBytes: 1024);
        var listedListing = await connector.ListAsync(CancellationToken.None);
        var listed = listedListing.Items;

        listed.Select(l => l.Id).Should().NotContain("docs/two-kib.md");
        listed.Select(l => l.Id).Should().Contain("docs/scheduler.md",
            "the fixture's own documents are all under a kibibyte and are still listed");
        (await Connector().ListAsync(CancellationToken.None)).Items.Select(l => l.Id)
            .Should().Contain("docs/two-kib.md", "the same file is a document under the default cap");
        listedListing.Warnings.Should().Equal(new[]
        {
            $"docs/two-kib.md: {new FileInfo(big).Length} bytes is over the 1024 "
            + "byte DOCLENS_MAX_FILE_BYTES limit, skipped"
        }, "the configured cap is the number the warning quotes");
    }

    /// <summary>A file of exactly the cap is listed: the rule is "over the limit", not "at it".</summary>
    [Fact]
    public async Task AFileOfExactlyTheSizeCap_IsStillListed()
    {
        var atTheLimit = Path.Combine(_corpus.Root, "docs", "exactly.md");
        using (var stream = new FileStream(atTheLimit, FileMode.Create, FileAccess.Write))
            stream.SetLength(ConnectorSettings.DefaultMaxFileBytes);
        new FileInfo(atTheLimit).Length.Should().Be(ConnectorSettings.DefaultMaxFileBytes, "the boundary is the boundary");

        var connector = Connector();
        var listedListing = await connector.ListAsync(CancellationToken.None);
        var listed = listedListing.Items;

        listed.Select(l => l.Id).Should().Contain("docs/exactly.md");
        listedListing.Warnings.Should().BeEmpty("nothing was skipped, so nothing is stated");
    }

    /// <summary>
    /// The walk observes the caller's token, so a cancelled call stops walking a large corpus. Every
    /// file is held open with <c>FileShare.None</c> first, so the exception tells the two failures
    /// apart: a cancellation means it stopped, an <c>IOException</c> that it tried to read a file.
    /// </summary>
    [Fact]
    public async Task AnAlreadyCancelledListing_StopsBeforeItReadsAnything()
    {
        var paths = Directory.GetFiles(_corpus.Root, "*.md", SearchOption.AllDirectories);
        var locks = new List<FileStream>();
        try
        {
            foreach (var path in paths)
                locks.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None));
            var read = () => File.ReadAllText(paths[0]);
            read.Should().Throw<IOException>("the exclusive lock must actually stop a read");

            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            var act = async () => await Connector().ListAsync(cancelled.Token);
            await act.Should().ThrowAsync<OperationCanceledException>(
                "a cancelled listing stops; it does not read a file and fail on the lock");
        }
        finally
        {
            foreach (var handle in locks)
                handle.Dispose();
        }
    }

    /// <summary>
    /// A directory the process cannot read makes the listing short, and a short
    /// listing is not evidence that anything was deleted. Removing a source
    /// takes its sections out of every answer, and that is not something a
    /// permission change may do behind somebody's back — so nothing is removed
    /// over such a listing, and every answer says why.
    /// </summary>
    [Fact]
    public async Task AnUnreadableDirectory_RemovesNothing_AndTheAnswerSaysWhy()
    {
        using var service = await _corpus.LoadedAsync();
        var locked = Path.Combine(_corpus.Root, "docs");
        var problem = PlatformPermissions.TryDenyRead(locked);
        try
        {
            if (problem != null)
            {
                PlatformPermissions.RefusedByThePlatform(problem);
                return;
            }

            var envelope = await service.MapAsync(CancellationToken.None);
            var report = service.LastSyncReport!;
            report.SourcesRemoved.Should().Be(0, "the listing was short, not authoritative");
            report.UnitsRemoved.Should().Be(0);
            report.Reasons.Should().Contain("the source listing was incomplete; removals were not applied");

            service.Corpus.Units.InSource("docs/workers.md").Should().NotBeEmpty("a section in a directory nobody could read is still in the index");

            TestCorpus.Meta(envelope)["reasons"]!.Values<string>().Should()
                .Contain("corpus-wide: the source listing was incomplete; removals were not applied");
        }
        finally
        {
            PlatformPermissions.RestoreRead(locked);
        }
    }
}
