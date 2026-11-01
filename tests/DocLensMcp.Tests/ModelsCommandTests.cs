using FluentAssertions;

namespace DocLensMcp.Tests;

// `doclens models` in process, over FakeModelServer: it fetches the configured model's file, says where it is
// and that its hash checked, shows progress on the error stream, and on a second run finds the file and fetches
// nothing. The model itself is never run here, so `doclens models --check` against the real files is outside these tests.
public sealed class ModelsCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "doclens-tests", Guid.NewGuid().ToString("N"));
    private readonly byte[] _file = new byte[300_000];

    public ModelsCommandTests()
    {
        new Random(5).NextBytes(_file);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private ModelProfile Profile => ModelProfiles.BgeSmall with
    {
        Name = "tiny",
        Url = "https://huggingface.co/test/tiny-gguf/resolve/0123456789abcdef0123456789abcdef01234567/tiny.gguf",
        Sha256 = ContentHash.Of(_file),
        Bytes = _file.Length
    };

    private ModelsCommand Command(FakeModelServer server, DocLensConfig config)
    {
        var http = new HttpClient(server);
        var store = new ModelStore(config.ModelDir, Path.Combine(_root, "models"), new ModelDownload(http, TimeProvider.System));
        var runtime = new LlamaRuntime(store, 1, NullLog.Instance);
        var (embedder, embedderOff) = ProviderSet.Embedding(config, runtime, http, TimeProvider.System, NullLog.Instance);
        var (reranker, rerankerOff) = ProviderSet.Reranking(config, runtime);
        var owned = new[] { embedder as IDisposable, reranker as IDisposable, runtime, store, http }.OfType<IDisposable>().ToList();
        return new ModelsCommand(config, new ProviderSet(embedder, embedderOff, reranker, rerankerOff, owned), store, TimeProvider.System);
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(ModelsCommand command, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await command.RunAsync(args, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task TheConfiguredModel_IsFetched_Checked_AndNamed_AndASecondRunFetchesNothing()
    {
        var server = new FakeModelServer(_file);
        var config = new DocLensConfig { EmbedProfile = Profile };
        var path = Path.Combine(_root, "models", "tiny.gguf");

        using (var command = Command(server, config))
        {
            var (exit, output, error) = await RunAsync(command);

            exit.Should().Be(ModelsCommand.Ready, error);
            output.Should().Be($"tiny (MIT): {path}, 300000 bytes, SHA-256 verified\n");
            error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().StartWith("doclens models: tiny.gguf 0% (0.0 of 0.3 MiB)")
                .And.EndWith("doclens models: tiny.gguf 100% (0.3 of 0.3 MiB)");
        }
        File.ReadAllBytes(path).Should().Equal(_file);
        var asked = server.Requests.Count;

        using (var again = Command(server, config))
        {
            var (exit, output, error) = await RunAsync(again);

            exit.Should().Be(ModelsCommand.Ready);
            output.Should().Be($"tiny (MIT): {path}, 300000 bytes, SHA-256 verified\n");
            error.Should().BeEmpty("the file was on disk and matched, so nothing was fetched");
        }
        server.Requests.Count.Should().Be(asked);
    }

    /// <summary>A model that cannot be fetched is stated on the error stream, and the command fails.</summary>
    [Fact]
    public async Task AModelThatCannotBeFetched_IsStated_AndTheCommandFails()
    {
        var server = new FakeModelServer(_file) { RedirectTo = "https://example.com/tiny.gguf" };
        using var command = Command(server, new DocLensConfig { EmbedProfile = Profile });

        var (exit, output, error) = await RunAsync(command);

        exit.Should().Be(ModelsCommand.Failed);
        output.Should().BeEmpty();
        error.Should().EndWith("doclens models: tiny: tiny.gguf: huggingface.co redirected to example.com, "
            + "which is not a Hugging Face host doclens follows\n");
    }

    [Fact]
    public async Task ASettingThatDidNotParse_IsRepeated_BeforeAnythingIsFetched()
    {
        var config = DocLensConfig.Read(name => name switch
        {
            "DOCLENS_EMBEDDINGS" => "off",
            "DOCLENS_RERANK_MODEL" => "nope",
            _ => null
        });
        using var command = Command(new FakeModelServer(_file), config);

        var (exit, output, error) = await RunAsync(command);

        exit.Should().Be(ModelsCommand.Ready);
        output.Should().Be("no local model is configured: DOCLENS_EMBEDDINGS is not local and DOCLENS_RERANK is not local\n");
        error.Should().Be("doclens models: DOCLENS_RERANK_MODEL='nope' is not one of jina-reranker-v1-tiny-en, bge-reranker-v2-m3; "
            + "using jina-reranker-v1-tiny-en\n");
    }

    [Theory]
    [InlineData("--chek")]
    [InlineData("--check", "extra")]
    public async Task AnArgumentItDoesNotTake_IsItsUsageLine(params string[] args)
    {
        using var command = Command(new FakeModelServer(_file), new DocLensConfig { EmbedProfile = Profile });

        var (exit, output, error) = await RunAsync(command, args);

        exit.Should().Be(ModelsCommand.CannotRun);
        output.Should().BeEmpty();
        error.Should().Be($"doclens models: {string.Join(' ', args)} is not an argument it takes\nusage: doclens models [--check]\n");
    }
}
