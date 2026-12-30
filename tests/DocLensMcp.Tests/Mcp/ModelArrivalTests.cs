using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// The install order is: the client starts the server, whose model file is not there yet, and then `doclens models`
// fetches it. A corpus opened while its embedding model's file was not on disk whole is opened again, as a load opens
// it, by the next call that verifies the corpus once the file is there: its pieces are cut by the model's tokens, in
// that cut's own index, and embedded. The look is the model's report, which reads the file's size and never hashes it,
// so a file that arrives and fails its check is checked once and named as the reason, as a load names it. health_check,
// which does not synchronize, opens nothing again, and nor does a call in manual sync mode, where only load_corpus reads
// the sources. Each call here goes through the dispatcher, as a client's does.
public sealed class ModelArrivalTests : IDisposable
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private const string NoVector = "corpus-wide: 8 pieces have no vector, and none is made: ";

    /// <summary>A server whose only model is <paramref name="embedder"/>, in <paramref name="sync"/> mode, with the corpus loaded.</summary>
    private async Task<(McpHarnessOps Ops, TestTools Tools)> ServeAsync(FakeEmbedder embedder, SyncMode sync = SyncMode.Strict)
    {
        var config = _corpus.Config with { Sync = sync };
        var tools = FakeEmbedder.Tools(config, embedder);
        var ops = new McpHarnessOps(Composition.ServerForTests(config, tools.ToolSet, toolCallTimeout: _bound, log: NullLog.Instance));
        (await ops.CallToolAsync("load_corpus", new { corpusPath = _corpus.Root }))["success"]!.Value<bool>().Should().BeTrue();
        return (ops, tools);
    }

    private static async Task<string[]> SearchReasonsAsync(McpHarnessOps ops) =>
        (await ops.CallToolAsync("search", new { query = "heartbeats" }))["meta"]!["reasons"]!.Values<string>().Select(r => r!).ToArray();

    /// <summary>
    /// The model is not on disk at the load, so search says so; once its file is there, health_check leaves the corpus as
    /// it is, and the next search opens it again under the model's cut, in an index of that cut beside the first, and its
    /// pieces are embedded. The model is checked and loaded once.
    /// </summary>
    [Fact]
    public async Task AModelThatArrivesAfterTheLoad_IsUsedFromTheNextCallThatVerifies()
    {
        var embedder = new FakeEmbedder(counter: new WordTokenCounter()) { OnDisk = false };
        var (ops, tools) = await ServeAsync(embedder);
        using var _ = tools;
        var approximate = tools.Corpus.Index.FilePath;
        (await SearchReasonsAsync(ops)).Should().Contain(NoVector + FakeEmbedder.NotDownloaded);

        embedder.OnDisk = true;
        (await ops.CallToolAsync("health_check"))["success"]!.Value<bool>().Should().BeTrue();
        tools.Corpus.Index.FilePath.Should().Be(approximate, "health_check does not synchronize, so it opens nothing again");

        (await SearchReasonsAsync(ops)).Should().NotContain(r => r.Contains(FakeEmbedder.NotDownloaded, StringComparison.Ordinal));
        tools.Corpus.Index.FilePath.Should().NotBe(approximate, "the corpus is opened again under the model's cut, in that cut's index");
        tools.Corpus.Plan.Embedder.Should().BeSameAs(embedder);
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(_bound);
        (await SearchReasonsAsync(ops)).Should().Equal("search results are ranked, not exhaustive");
        embedder.Loads.Should().Be(1, "the model is checked and loaded once, when it is used");
        File.Exists(approximate).Should().BeTrue("the approximate cut's index stays for a server that cuts so");
    }

    /// <summary>
    /// A file that arrives but fails its SHA-256 is not used: the next search states that failure, as a load would, and the
    /// calls after it do not check the file again.
    /// </summary>
    [Fact]
    public async Task AModelThatArrivesAndFailsItsCheck_IsNotUsed_TheCheckIsTheReason_AndItIsCheckedOnce()
    {
        const string Refused = "fake-embedder.gguf does not match its SHA-256 and was deleted; `doclens models` or `npx -y doclens-mcp models` downloads it again";
        var embedder = new FakeEmbedder(counter: new WordTokenCounter(), loadFailure: new ModelUnavailableException(Refused)) { OnDisk = false };
        var (ops, tools) = await ServeAsync(embedder);
        using var _ = tools;
        (await SearchReasonsAsync(ops)).Should().Contain(NoVector + FakeEmbedder.NotDownloaded);

        embedder.OnDisk = true;
        (await SearchReasonsAsync(ops)).Should().Contain(NoVector + Refused);
        (await SearchReasonsAsync(ops)).Should().Contain(NoVector + Refused);

        embedder.Loads.Should().Be(1, "a file that failed its check is not hashed again on every call");
        tools.Corpus.Plan.Embedder.Should().BeNull();
        embedder.Batches.Should().Be(0);
    }

    /// <summary>
    /// A model file still being copied into DOCLENS_MODEL_DIR is on disk at a size not its own, which its report says is
    /// failed; it has not arrived until it is there at its own size.
    /// </summary>
    [Fact]
    public void AModelFileStillBeingCopied_HasNotArrived_UntilItIsAtItsOwnSize()
    {
        var model = new ReportedModel { State = ModelStates.Missing };
        var plan = new EmbeddingPlan(PieceSizing.Approximate, null, FakeEmbedder.NotDownloaded, model);

        plan.ModelArrived.Should().BeFalse();
        model.State = ModelStates.Failed;
        plan.ModelArrived.Should().BeFalse("a file at a size not its own is still arriving, or is not the model");
        model.State = ModelStates.Present;
        plan.ModelArrived.Should().BeTrue();
        new EmbeddingPlan(PieceSizing.Approximate, null, null).ModelArrived.Should().BeFalse("a plan that waits for no model has none to arrive");
    }

    /// <summary>A model that is only its report, in whichever state a test sets.</summary>
    private sealed class ReportedModel : IEmbedder
    {
        public string State { get; set; } = ModelStates.Missing;

        public string Name => "reported";

        public string Identity => "0123456789abcdef";

        public Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public ModelReport Report() => new("local", Name, Identity, 8, State, null, null, null, null);
    }

    /// <summary>In manual sync mode a call answers from the last load, so the model that arrived waits for load_corpus.</summary>
    [Fact]
    public async Task InManualSyncMode_AModelThatArrives_IsUsedFromTheNextLoad()
    {
        var embedder = new FakeEmbedder(counter: new WordTokenCounter()) { OnDisk = false };
        var (ops, tools) = await ServeAsync(embedder, SyncMode.Manual);
        using var _ = tools;
        var approximate = tools.Corpus.Index.FilePath;

        embedder.OnDisk = true;
        (await SearchReasonsAsync(ops)).Should().Contain(NoVector + FakeEmbedder.NotDownloaded);
        tools.Corpus.Index.FilePath.Should().Be(approximate);

        (await ops.CallToolAsync("load_corpus", new { corpusPath = _corpus.Root }))["success"]!.Value<bool>().Should().BeTrue();
        tools.Corpus.Index.FilePath.Should().NotBe(approximate);
        tools.Corpus.Plan.Embedder.Should().BeSameAs(embedder);
    }
}
