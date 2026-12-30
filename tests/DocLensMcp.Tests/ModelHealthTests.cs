using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Which model providers a configuration makes, and what health_check says about each: its profile and identity,
// where its file is and how much of it is on disk, its state, and why it is off. Nothing here downloads or runs a
// model: a missing file is reported missing, a file that is no model fails to load, and a test that needs a
// provider in any other state gives a fake one.
public sealed class ModelHealthTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>An embedder that answers with a fixed vector and reports whatever the test says it stands at.</summary>
    private sealed class FakeEmbedder(ModelReport report) : IEmbedder
    {
        public string Name => report.Model ?? "fake";
        public string Identity => report.Identity ?? "fake";
        public Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken) => Task.FromResult<float[]?>(new[] { 1f });

        public Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult(texts.Select(_ => (float[]?)new[] { 1f }).ToArray());

        public Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken) => Task.FromResult<IModelTokenCounter?>(null);
        public ModelReport Report() => report;
    }

    private static async Task<JToken> Models(TestTools tools) =>
        TestCorpus.Data(await tools.GetHealthCheckAsync(CancellationToken.None))["models"]!;

    private (ModelStore Store, ProviderSet Providers) Configured(DocLensConfig config, ILog? log = null)
    {
        var http = new HttpClient(new FakeModelServer(Array.Empty<byte>()));
        var store = new ModelStore(config.ModelDir, DataDirectory.ModelsFolder(_corpus.DataDir), new ModelDownload(http, TimeProvider.System));
        var runtime = new LlamaRuntime(store, 1, log ?? NullLog.Instance);
        var (embedder, embedderOff) = ProviderSet.Embedding(config, runtime, http, TimeProvider.System, log ?? NullLog.Instance);
        var (reranker, rerankerOff) = ProviderSet.Reranking(config, runtime);
        var owned = new[] { embedder as IDisposable, reranker as IDisposable, runtime, store, http }.OfType<IDisposable>().ToList();
        return (store, new ProviderSet(embedder, embedderOff, reranker, rerankerOff, owned));
    }

    /// <summary>health_check carries what each provider reports, field for field, in the wire's order.</summary>
    [Fact]
    public async Task HealthCheck_ReportsEachModel_AsItsProviderStands()
    {
        var downloading = new ModelReport("local", "bge-small-en-v1.5", "an-identity", 384, ModelStates.Downloading,
            "/data/models/bge-small-en-v1.5-f16.gguf", 1000, 67_308_128, null);
        var providers = new ProviderSet(new FakeEmbedder(downloading), null, null, ProviderSet.Off("off", null, "DOCLENS_RERANK is off"),
            Array.Empty<IDisposable>());
        using var tools = new TestTools(Composition.ForTests(_corpus.Config, providers: providers));

        var models = await Models(tools);

        models["embedding"]!.ToString(Newtonsoft.Json.Formatting.None).Should().Be(TestCorpus.Compact(
            "{'mode':'local','model':'bge-small-en-v1.5','identity':'an-identity','dimensions':384,'state':'downloading',"
            + "'location':'/data/models/bge-small-en-v1.5-f16.gguf','bytes':1000,'totalBytes':67308128,'problem':null}"));
        models["reranker"]!.ToString(Newtonsoft.Json.Formatting.None).Should().Be(TestCorpus.Compact(
            "{'mode':'off','model':null,'identity':null,'dimensions':null,'state':'off','location':null,'bytes':null,"
            + "'totalBytes':null,'problem':'DOCLENS_RERANK is off'}"));
    }

    /// <summary>With the defaults, the local model is configured and not yet on disk, and health_check says how to get it.</summary>
    [Fact]
    public async Task WithTheDefaults_HealthCheckSaysTheModelIsNotDownloaded_AndCreatesNothing()
    {
        using var tools = _corpus.NewTools();

        var embedding = (await Models(tools))["embedding"]!;

        embedding["mode"]!.Value<string>().Should().Be("local");
        embedding["model"]!.Value<string>().Should().Be("bge-small-en-v1.5");
        embedding["identity"]!.Value<string>().Should().Be(ModelProfiles.BgeSmall.Identity);
        embedding["dimensions"]!.Value<int>().Should().Be(384);
        embedding["state"]!.Value<string>().Should().Be("missing");
        embedding["location"]!.Value<string>().Should().Be(Path.Combine(_corpus.DataDir, "models", "bge-small-en-v1.5-f16.gguf").Replace('\\', '/'));
        embedding["bytes"]!.Value<long>().Should().Be(0);
        embedding["totalBytes"]!.Value<long>().Should().Be(67_308_128);
        embedding["problem"]!.Value<string>().Should().Be("bge-small-en-v1.5-f16.gguf is not downloaded yet; `doclens models` or `npx -y doclens-mcp models` downloads it");
        Directory.Exists(Path.Combine(_corpus.DataDir, "models")).Should().BeFalse("asking where a model stands creates nothing");
    }

    [Fact]
    public void ModelsThatAreOff_AreReportedOff_WithTheSettingThatTurnedThemOff()
    {
        var (_, providers) = Configured(_corpus.Config with { Embeddings = EmbeddingsMode.Off });
        using (providers)
        {
            providers.Embedder.Should().BeNull();
            providers.EmbeddingReport().Should().Be(ProviderSet.Off("off", null, "DOCLENS_EMBEDDINGS is off"));
            providers.Reranker.Should().BeNull();
            providers.RerankerReport().Should().Be(ProviderSet.Off("off", null, "DOCLENS_RERANK is off"));
        }
    }

    [Fact]
    public void ALocalReranker_IsConfigured_AndReportedFromItsFile()
    {
        var (_, providers) = Configured(_corpus.Config with { Rerank = RerankMode.Local, RerankProfile = ModelProfiles.BgeRerankerM3 });
        using (providers)
        {
            providers.Reranker.Should().BeOfType<LlamaReranker>().Which.Name.Should().Be("bge-reranker-v2-m3");
            var report = providers.RerankerReport();
            (report.Mode, report.Model, report.State, report.TotalBytes).Should().Be(("local", "bge-reranker-v2-m3", ModelStates.Missing, 635_676_416L));
        }
    }

    /// <summary>An endpoint that cannot run leaves the embedder off with the reason, said once in the log at start.</summary>
    [Theory]
    [InlineData(null, "nomic", "DOCLENS_EMBEDDINGS=endpoint requires DOCLENS_EMBED_ENDPOINT and DOCLENS_EMBED_MODEL")]
    [InlineData("http://localhost:11434", null, "DOCLENS_EMBEDDINGS=endpoint requires DOCLENS_EMBED_ENDPOINT and DOCLENS_EMBED_MODEL")]
    [InlineData("http://api.example.com/v1", "nomic", "DOCLENS_EMBED_ENDPOINT must use https: http sends the credential in the clear "
        + "(got http://api.example.com/v1). Only localhost, 127.0.0.1 and ::1 may use http.")]
    public void AnEndpointThatCannotRun_IsOff_WithItsReason(string? endpoint, string? model, string problem)
    {
        var log = new FakeLog();
        var (_, providers) = Configured(_corpus.Config with { Embeddings = EmbeddingsMode.Endpoint, EmbedEndpoint = endpoint, EmbedModel = model }, log);
        using (providers)
        {
            providers.Embedder.Should().BeNull();
            providers.EmbeddingReport().Should().Be(ProviderSet.Off("endpoint", model, problem));
            log.Lines.Should().Equal("Warning: embeddings: " + problem);
        }
    }

    [Fact]
    public void AnEndpointThatCanRun_IsTheEmbedder()
    {
        var (_, providers) = Configured(_corpus.Config with
        {
            Embeddings = EmbeddingsMode.Endpoint,
            EmbedEndpoint = "http://localhost:11434",
            EmbedModel = "nomic-embed-text"
        });
        using (providers)
        {
            providers.Embedder.Should().BeOfType<OpenAiCompatibleEmbedder>();
            (providers.EmbeddingReport().Mode, providers.EmbeddingReport().State).Should().Be(("endpoint", ModelStates.Endpoint));
        }
    }

    [Fact]
    public void AProvider_IsGivenOrReportedOff_NeverBothAndNeverNeither()
    {
        var off = ProviderSet.Off("off", null, "off");
        var embedder = new FakeEmbedder(off);

        var both = () => new ProviderSet(embedder, off, null, off, Array.Empty<IDisposable>());
        var neither = () => new ProviderSet(null, null, null, off, Array.Empty<IDisposable>());

        both.Should().Throw<ArgumentException>();
        neither.Should().Throw<ArgumentException>();
    }

    /// <summary>
    /// A local model is loaded on first use from a file the store has checked, never downloaded there: with no file,
    /// using it is a stated problem, and its report, which health_check carries, still says missing. Nothing at all
    /// is loaded for no input.
    /// </summary>
    [Fact]
    public async Task ALocalModelWithNoFile_IsAStatedProblem_AndNoInputLoadsNothing()
    {
        var (_, providers) = Configured(_corpus.Config with { Rerank = RerankMode.Local });
        using (providers)
        {
            var embedder = providers.Embedder!;
            (await embedder.EmbedDocumentsAsync(Array.Empty<string>(), CancellationToken.None)).Should().BeEmpty();
            (await providers.Reranker!.ScoreAsync("question", Array.Empty<string>(), CancellationToken.None)).Should().BeEmpty();

            var embed = () => embedder.EmbedQueryAsync("how is it drawn", CancellationToken.None);
            (await embed.Should().ThrowAsync<ModelUnavailableException>()).Which.Message.Should()
                .Be("bge-small-en-v1.5-f16.gguf is not downloaded yet; `doclens models` or `npx -y doclens-mcp models` downloads it");
            var count = () => embedder.TokenCounterAsync(CancellationToken.None);
            await count.Should().ThrowAsync<ModelUnavailableException>();

            providers.EmbeddingReport().State.Should().Be(ModelStates.Missing, "a file not on disk is missing, not a failed load");
        }
    }

    /// <summary>
    /// A file that matches its profile's hash but is no model fails in llama.cpp; that is a provider failure naming
    /// the model, and its report, which health_check carries, says the load failed and why.
    /// </summary>
    [Fact]
    public async Task AFileThatIsNoModel_FailsToLoad_AndIsReportedFailed()
    {
        var notAModel = new byte[4096];
        new Random(3).NextBytes(notAModel);
        var profile = ModelProfiles.BgeSmall with
        {
            Name = "garbage",
            Url = "https://huggingface.co/test/garbage/resolve/0123456789abcdef0123456789abcdef01234567/garbage.gguf",
            Sha256 = ContentHash.Of(notAModel),
            Bytes = notAModel.Length
        };
        Directory.CreateDirectory(DataDirectory.ModelsFolder(_corpus.DataDir));
        File.WriteAllBytes(Path.Combine(DataDirectory.ModelsFolder(_corpus.DataDir), "garbage.gguf"), notAModel);
        var (_, providers) = Configured(_corpus.Config with { EmbedProfile = profile });
        using (providers)
        {
            var embed = () => providers.Embedder!.EmbedQueryAsync("how is it drawn", CancellationToken.None);

            (await embed.Should().ThrowAsync<ProviderException>()).Which.Message.Should().StartWith("garbage did not load: ");
            var report = providers.EmbeddingReport();
            report.State.Should().Be(ModelStates.Failed);
            report.Problem.Should().StartWith("garbage did not load: ");
        }
    }
}
