using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A source that cannot be read degrades that source and no other. Its units stay as the last good
// read left them, its stored version does not move so the next call reads it again, and every
// answer is best_effort naming it until it is readable. Only a failed listing is
// VERIFICATION_FAILED, and a load_corpus that fails leaves the corpus that was open answering.
public sealed class SourceFailureTests : IDisposable
{
    private const string Contractors = "policies/access.md#Contractors";

    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>Holds a file the way another program does when it will not share it.</summary>
    private FileStream Lock(string sourceId) =>
        new(_handbook.SourcePath(sourceId), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    private void EditTheContractorsSection() => _handbook.WriteSource("policies/access.md",
        _handbook.ReadSource("policies/access.md").Replace(
            "for the length of the engagement, renewed every 90 days.",
            "for the length of the engagement, renewed every 90 calendar days.", StringComparison.Ordinal));

    private static async Task<JObject> ContractorsAsync(TestTools service) =>
        TestCorpus.ToJObject(await service.GetAsync(Contractors, null, CancellationToken.None));

    /// <summary>
    /// In a running session, one changed file held open with FileShare.None degrades only that source;
    /// the calls are not VERIFICATION_FAILED.
    /// </summary>
    [Fact]
    public async Task AChangedFileHeldOpen_DegradesThatSourceOnly_AndIsReadOnTheNextCall()
    {
        var log = new FakeLog();
        using var service = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await service.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        var storedVersion = service.Store.Scalar<string>("SELECT version FROM sources WHERE id = 'policies/access.md'");
        EditTheContractorsSection();

        JObject staging, contractors;
        using (Lock("policies/access.md"))
        {
            staging = TestCorpus.ToJObject(await service.GetAsync("runbooks/staging.md", null, CancellationToken.None));
            contractors = await ContractorsAsync(service);
        }

        staging["success"]!.Value<bool>().Should().BeTrue("a question about another document is answered");
        staging["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
        staging["meta"]!["reasons"]!.Values<string>().Should().Equal(
            "corpus-wide: 1 source could not be read in the last sync: policies/access.md");

        contractors["data"]!["text"]!.Value<string>().Should().Contain("renewed every 90 days.",
            "what the last good read of the policy said is kept exactly");
        service.Store.Scalar<string>("SELECT version FROM sources WHERE id = 'policies/access.md'")
            .Should().Be(storedVersion, "the stored version does not move, so the next call reads the file again");
        service.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'policies/access.md'")!
            .Should().StartWith("IOException: ", "the source carries the exception type and message");
        log.Lines.Should().Contain(l => l.StartsWith("Warning: sync: could not read policies/access.md (IOException)", StringComparison.Ordinal),
            "the operator is told which source and what broke:\n" + string.Join("\n", log.Lines));

        // The file is readable again: the next call reads it, and nothing is left to say.
        var after = await ContractorsAsync(service);
        after["meta"]!["completeness"]!.Value<string>().Should().Be("complete");
        after["meta"]!["reasons"]!.Should().BeEmpty();
        service.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'policies/access.md'").Should().BeNull();
        after["data"]!["text"]!.Value<string>().Should().Contain("renewed every 90 calendar days.");
    }

    /// <summary>
    /// A file held open while the process starts does not leave the corpus unloaded
    /// (CORPUS_NOT_LOADED): the auto-load loads the rest and names the one file it could not read.
    /// </summary>
    [Fact]
    public async Task AutoLoad_WithAFileHeldOpen_LoadsTheRest_AndNamesTheFile()
    {
        var config = _handbook.Config with { CorpusPath = _handbook.Root };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        var server = Composition.ServerForTests(config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        using (Lock("runbooks/staging.md"))
            await server.AutoLoadCorpusAsync(CancellationToken.None);

        tools.IsLoaded.Should().BeTrue("one unreadable file does not stop a corpus from loading");
        tools.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'runbooks/staging.md'")!
            .Should().StartWith("IOException: ", "a source listed and never read is stored with why");
        tools.Store.Scalar<string>("SELECT version FROM sources WHERE id = 'runbooks/staging.md'")
            .Should().Be("", "it was never read, so no version is stored and the next call reads it");
        var contractors = await new McpHarnessOps(server).CallToolAsync("get", new { key = Contractors });
        contractors["data"]!["text"]!.Value<string>().Should().Contain("renewed every 90 days.");
        contractors["meta"]!["completeness"]!.Value<string>().Should().Be("complete",
            "the runbook is readable again by the time this call verifies, and was read on it");

        var health = await new McpHarnessOps(server).CallToolAsync("health_check");
        health["data"]!["corpus"]!["loaded"]!.Value<bool>().Should().BeTrue();
    }

    /// <summary>While the file stays unreadable, a call on a started server says which one.</summary>
    [Fact]
    public async Task AutoLoad_WithAFileHeldOpen_StatesItOnEveryAnswerUntilItIsRead()
    {
        var config = _handbook.Config with { CorpusPath = _handbook.Root };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        var server = Composition.ServerForTests(config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        using (Lock("runbooks/staging.md"))
        {
            await server.AutoLoadCorpusAsync(CancellationToken.None);
            var contractors = await new McpHarnessOps(server).CallToolAsync("get", new { key = Contractors });
            contractors["success"]!.Value<bool>().Should().BeTrue();
            contractors["data"]!["text"]!.Value<string>().Should().Contain("renewed every 90 days.");
            contractors["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
            contractors["meta"]!["reasons"]!.Values<string>().Should().Equal(
                "corpus-wide: 1 source could not be read in the last sync: runbooks/staging.md");
        }
    }

    // ---- a failed load leaves the open corpus answering --------

    private async Task<TestTools> HandbookWithAnOtherCorpusWhoseListingThrowsAsync(string other)
    {
        var failing = new FakeConnector(other) { ListFailure = () => new IOException("the other corpus moved") };
        var service = new TestTools(_handbook.Config, () => TestCorpus.FixedNow,
            path => path.Replace('\\', '/').EndsWith("/other", StringComparison.Ordinal)
                ? failing
                : new FileSystemConnector(path, TestConnectors.Settings()));
        TestCorpus.Data(await service.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        return service;
    }

    private static async Task TheHandbookStillAnswersAsync(TestTools service, string root)
    {
        var contractors = await ContractorsAsync(service);
        contractors["data"]!["text"]!.Value<string>().Should().Contain("renewed every 90 days.");
        contractors["meta"]!["completeness"]!.Value<string>().Should().Be("complete");
        var health = TestCorpus.Data(await service.GetHealthCheckAsync(CancellationToken.None))["corpus"]!;
        health["corpusPath"]!.Value<string>().Should().Be(Path.GetFullPath(root).Replace('\\', '/'));
    }

    [Fact]
    public async Task ALoadOfAMissingDirectory_LeavesTheOpenCorpusAnswering()
    {
        var other = Path.Combine(Directory.GetParent(_handbook.Root)!.FullName, "other");
        using var service = await HandbookWithAnOtherCorpusWhoseListingThrowsAsync(other);

        TestCorpus.ErrorOf(await service.LoadCorpusAsync(Path.Combine(_handbook.Root, "nope"), null, CancellationToken.None),
            ErrorCodes.CorpusPathNotFound);

        await TheHandbookStillAnswersAsync(service, _handbook.Root);
    }

    [Fact]
    public async Task ALoadWhoseListingThrows_IsAVerificationFailure_AndLeavesTheOpenCorpusAnswering()
    {
        var other = Path.Combine(Directory.GetParent(_handbook.Root)!.FullName, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "readme.md"), "# Other\n\nOne section only.\n");
        using var service = await HandbookWithAnOtherCorpusWhoseListingThrowsAsync(other);

        var act = () => service.LoadCorpusAsync(other, null, CancellationToken.None);
        (await act.Should().ThrowAsync<VerificationFailedException>()).WithMessage("the other corpus moved");

        await TheHandbookStillAnswersAsync(service, _handbook.Root);
    }
}
