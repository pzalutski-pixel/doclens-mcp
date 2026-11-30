using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// get is the one resolver: a document, a heading path, a piece, a span, a range of lines.
// Every source key any other tool hands out must come back through it.
public sealed class GetTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static async Task<JToken> Get(TestTools service, string key, int? maxChars = null) =>
        TestCorpus.Data(await service.GetAsync(key, maxChars, CancellationToken.None));

    [Fact]
    public async Task AKey_IsAnExactAnswer_AndPointsOnward()
    {
        using var service = await _corpus.LoadedAsync();

        var document = await service.GetAsync("docs/workers.md", null, CancellationToken.None);
        var section = await service.GetAsync("docs/workers.md#Capacity", null, CancellationToken.None);

        TestCorpus.Meta(document)["completeness"]!.Value<string>().Should().Be("complete");
        TestCorpus.Meta(section)["completeness"]!.Value<string>().Should().Be("complete");
        TestCorpus.ToJObject(document)["suggestedNextTools"]!.Values<string>().Should().Equal("search", "map");
        TestCorpus.ToJObject(section)["suggestedNextTools"]!.Values<string>().Should().Equal("search", "get");
    }

    /// <summary>
    /// A source's version is the signal its connector answers with, not a hash
    /// of its own text: a file's modification time and size. That is the value
    /// the sync diff compares, so it is the value an answer has to show.
    /// </summary>
    [Fact]
    public async Task DocumentVersion_IsTheConnectorsOwnSignal()
    {
        using var handbook = TestCorpus.CopyExample("handbook");
        using var service = handbook.NewTools();
        (await service.LoadCorpusAsync(handbook.Root, null, CancellationToken.None)).Should().NotBeNull();

        var data = TestCorpus.Data(await service.GetAsync("policies/access.md", null, CancellationToken.None));
        var version = data["version"]!.Value<string>()!;
        version.Should().StartWith("mtime:", "the filesystem connector's signal is the modification time and the size");
        version.Should().Contain(";size:" + new FileInfo(handbook.SourcePath("policies/access.md")).Length
            .ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task DocumentKey_ReturnsEveryUnitAndTheReassembledText()
    {
        using var service = await _corpus.LoadedAsync();
        var data = await Get(service, "docs/workers.md");

        data["source"]!.Value<string>().Should().Be("docs/workers.md");
        data["title"]!.Value<string>().Should().Be("Workers");
        data["version"]!.Value<string>()!.Should().StartWith("mtime:", "a document's version is the connector's own version signal");

        var units = data["sections"]!.ToList();
        units.Count.Should().Be(3);
        units.Select(u => u["heading"]!.Value<string>()).Should().Equal("Workers", "Workers / Capacity", "Workers / Heartbeats");
        // Bodies exclude their own heading line: the H1 section is empty, "Each worker
        // runs one job at a time." is 35 chars and the heartbeat sentence is 56.
        units.Select(u => u["chars"]!.Value<int>()).Should().Equal(0, 35, 56);
        units.Select(u => u["pieces"]!.Value<int>()).Should().Equal(new[] { 1, 1, 1 }, "an empty section is one empty piece");
        // workers.md: "# Workers" on line 1, "## Capacity" on 3 with its body on 5, "## Heartbeats" on 7 with its body on 9.
        units.Select(u => (u["lines"]!["first"]!.Value<int>(), u["lines"]!["last"]!.Value<int>())).Should().Equal((1, 1), (3, 5), (7, 9));
        data["date"]!.Value<string>().Should().NotBeNullOrEmpty("a document is dated by its file's modification time");

        // Reassembly is "heading line + blank line + body" per unit, joined by a
        // blank line; a heading with an empty body contributes its heading line
        // alone, so the text reads exactly like the normalized source.
        data["text"]!.Value<string>().Should().Be(
            "# Workers\n\n## Capacity\n\nEach worker runs one job at a time.\n\n## Heartbeats\n\nA worker that misses three heartbeats is marked offline.");
        data["truncated"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task LongDocument_IsCutAtMaxCharsAndSaysSo()
    {
        _corpus.WriteSource("docs/long.md", "# Long\n\n" + new string('x', 1000) + "\n");
        using var service = await _corpus.LoadedAsync();

        var capped = await Get(service, "docs/long.md", 300);
        capped["text"]!.Value<string>()!.Length.Should().Be(300);
        capped["truncated"]!.Value<bool>().Should().BeTrue("the document is '# Long' + a blank line + 1000 characters");

        // Math.Clamp(maxChars, 200, 200_000): anything smaller becomes 200.
        var clamped = await Get(service, "docs/long.md", 10);
        clamped["text"]!.Value<string>()!.Length.Should().Be(200);
        clamped["truncated"]!.Value<bool>().Should().BeTrue();

        var whole = await Get(service, "docs/long.md");
        whole["text"]!.Value<string>()!.Length.Should().Be(1008, "'# Long' (6) + '\\n\\n' (2) + 1000 body characters");
        whole["truncated"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task HeadingKey_ResolvesBySuffixAndByFullPath()
    {
        using var service = await _corpus.LoadedAsync();

        var bySuffix = await Get(service, "docs/scheduler.md#Retries");
        bySuffix["heading"]!.Value<string>().Should().Be("Job Scheduler / Retries", "the last segment resolves when it is unique");
        bySuffix["key"]!.Value<string>().Should().Be("docs/scheduler.md#Job Scheduler / Retries", "the key of the section the suffix named");
        bySuffix["text"]!.Value<string>().Should().Be("A failed step is retried at most three times.");
        bySuffix["lines"]!.ToString(Newtonsoft.Json.Formatting.None).Should().Be("{\"first\":14,\"last\":16}");
        bySuffix["firstPiece"]!.Value<int>().Should().Be(1);
        bySuffix["pieces"]!.Value<int>().Should().Be(1);
        bySuffix["span"]!.Type.Should().Be(JTokenType.Null, "the key carried no span");
        bySuffix["ambiguous"]!.Type.Should().Be(JTokenType.Null);

        var byFullPath = await Get(service, "docs/scheduler.md#Job Scheduler / Retries");
        byFullPath["heading"]!.Value<string>().Should().Be("Job Scheduler / Retries");
        byFullPath["text"]!.Value<string>().Should().Be("A failed step is retried at most three times.");
    }

    [Fact]
    public async Task SpanKey_QuotesTheExactCharactersAndIgnoresAnOutOfRangeSpan()
    {
        using var service = await _corpus.LoadedAsync();

        var inRange = await Get(service, "docs/scheduler.md#Job Scheduler / Priorities@0-4");
        inRange["span"]!.Value<string>().Should().Be("Jobs");
        inRange["text"]!.Value<string>().Should().Be("Jobs are scheduled strictly by priority; ties break by submission time.");

        // The Priorities unit is 71 chars; a span past its end yields no quote.
        var beyond = await Get(service, "docs/scheduler.md#Job Scheduler / Priorities@0-4000");
        beyond["span"]!.Type.Should().Be(JTokenType.Null);
        beyond["text"]!.Value<string>().Should().Be("Jobs are scheduled strictly by priority; ties break by submission time.");
    }

    [Fact]
    public async Task AmbiguousHeading_ListsEveryMatchAndReturnsTheFirst()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.WriteSource("docs/notes.md", "# Alpha\n\n## Notes\n\nAlpha notes.\n\n# Beta\n\n## Notes\n\nBeta notes.\n");

        var envelope = await service.GetAsync("docs/notes.md#Notes", null, CancellationToken.None);
        var data = TestCorpus.Data(envelope);
        data["ambiguous"]!.Values<string>().Should().Equal("Alpha / Notes", "Beta / Notes");
        data["heading"]!.Value<string>().Should().Be("Alpha / Notes", "the first match in ordinal order is returned");
        data["text"]!.Value<string>().Should().Be("Alpha notes.");
        TestCorpus.Meta(envelope)["reasons"]!.Values<string>().Should().Equal(
            "the heading 'Notes' names 2 sections of docs/notes.md; the first of them is shown");
    }

    [Fact]
    public async Task AbsoluteAndBackslashPaths_ResolveLikeTheRelativeId()
    {
        using var service = await _corpus.LoadedAsync();
        var relative = await Get(service, "docs/workers.md");

        var absolute = await Get(service, Path.Combine(_corpus.Root, "docs", "workers.md"));
        absolute["source"]!.Value<string>().Should().Be("docs/workers.md", "a path inside the corpus is relativized");
        absolute["title"]!.Value<string>().Should().Be("Workers");
        absolute["text"]!.Value<string>().Should().Be(relative["text"]!.Value<string>());

        // A Windows-style key: SourceKey.NormalizeSourceId folds '\' to '/' on every OS.
        var backslashes = await Get(service, @"docs\workers.md");
        backslashes["source"]!.Value<string>().Should().Be("docs/workers.md");
        backslashes["title"]!.Value<string>().Should().Be("Workers");
        backslashes["sections"]!.Count().Should().Be(3);
    }

    /// <summary>A key shaped like any id is read as a source id, and one the corpus does not hold is a missing source.</summary>
    [Fact]
    public async Task AKeyThatNamesNoSource_IsSourceNotFound_WhateverItLooksLike()
    {
        using var service = await _corpus.LoadedAsync();
        var error = TestCorpus.ErrorOf(
            await service.GetAsync("unt_00000000000000000000000ZZZ", null, CancellationToken.None), ErrorCodes.SourceNotFound);
        error["message"]!.Value<string>().Should().Be("No source 'unt_00000000000000000000000ZZZ' in the corpus");
    }

    [Fact]
    public async Task UnknownSource_IsSourceNotFoundWithARelativePathHint()
    {
        using var service = await _corpus.LoadedAsync();
        var error = TestCorpus.ErrorOf(
            await service.GetAsync("docs/nope.md", null, CancellationToken.None), ErrorCodes.SourceNotFound);
        error["message"]!.Value<string>().Should().Be("No source 'docs/nope.md' in the corpus");
        error["hint"]!.Value<string>().Should().Contain("relative to the corpus root");
    }

    [Fact]
    public async Task UnknownHeading_IsUnitNotFoundAndListsTheDocumentsHeadings()
    {
        using var service = await _corpus.LoadedAsync();
        var error = TestCorpus.ErrorOf(
            await service.GetAsync("docs/workers.md#Nope", null, CancellationToken.None), ErrorCodes.UnitNotFound);
        error["message"]!.Value<string>().Should().Be("No heading 'Nope' in docs/workers.md");
        error["context"]!["headings"]!.Values<string>().Should().Equal("Workers", "Workers / Capacity", "Workers / Heartbeats");
    }

    /// <summary>A heading that is not there lists the headings that are, capped at DOCLENS_MAX_RESULTS, with how many there are.</summary>
    [Fact]
    public async Task TheHeadingsContext_IsCappedAtMaxResults_WithItsTotal()
    {
        using var handbook = TestCorpus.CopyExample("handbook");
        using var tools = new TestTools(handbook.Config with { MaxResults = 3 }, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(handbook.Root, null, CancellationToken.None));

        var error = TestCorpus.ErrorOf(await tools.GetAsync("policies/access.md#Nowhere", null, CancellationToken.None), ErrorCodes.UnitNotFound);

        error["context"]!["headings"]!.Values<string>().Should().Equal("Access policy", "Access policy / Employees", "Access policy / Contractors");
        error["context"]!["headingsTotal"]!.Value<int>().Should().Be(4);
    }

    [Fact]
    public async Task EmptyKey_IsAnInvalidParameterError()
    {
        using var service = await _corpus.LoadedAsync();
        TestCorpus.ErrorOf(await service.GetAsync("   ", null, CancellationToken.None), ErrorCodes.InvalidParameter)
            ["message"]!.Value<string>().Should().Be("key must not be empty");
    }
}
