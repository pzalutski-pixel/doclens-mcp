using FluentAssertions;

namespace DocLensMcp.Tests;

// What another system hands over is read within a bound: a file is read up to DOCLENS_MAX_FILE_BYTES, an
// embedding endpoint's answer up to 16 MiB, and past it the read is a stated failure and the rest is never
// read. The embedding endpoint's redirect is never followed. The sites are loopback listeners behind the client
// the composition root builds for production, since only the real handler shows what it reads and whom it asks.
public sealed class BoundedAnswerTests
{
    private const long MiB = 1024 * 1024;

    private static OpenAiCompatibleEmbedder Embedder(LoopbackSite site, HttpClient client) =>
        new($"{site.Origin}/v1", "an-embedder", "sk-test", new RequestBound(TimeSpan.FromSeconds(5), "DOCLENS_TIMEOUT_SECONDS", TimeProvider.System),
            client, NullLog.Instance);

    [Fact]
    public async Task AnEmbeddingAnswerPastSixteenMebibytes_IsAStatedFailure_ReadNoFurther()
    {
        using var site = new LoopbackSite(async (_, stream, token) =>
        {
            await stream.WriteAsync(LoopbackSite.Head("200 OK", "Content-Type: application/json", "Connection: close"), token);
            await LoopbackSite.WriteAndHoldAsync(stream, 16 * MiB + 1, (byte)' ', token);
        });
        using var client = ModelDownload.Client();

        var embed = () => Embedder(site, client).EmbedQueryAsync("a", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        (await embed.Should().ThrowAsync<ProviderException>()).Which.Message.Should()
            .Be("Embedding endpoint answered more than 16 MiB; the answer was not read past it");
    }

    /// <summary>
    /// An endpoint that redirects to another port: the request is not sent again, so neither its body nor its key
    /// reaches the other port, and the failure names the host it pointed at.
    /// </summary>
    [Fact]
    public async Task ARedirectFromTheEmbeddingEndpoint_IsNotFollowed_AndNamesWhereItPointed()
    {
        using var elsewhere = LoopbackSite.Silent();
        using var site = new LoopbackSite((_, stream, token) => stream.WriteAsync(LoopbackSite.Head("307 Temporary Redirect",
            $"Location: {elsewhere.Origin}/v1/embeddings", "Content-Length: 0", "Connection: close"), token).AsTask());
        using var client = ModelDownload.Client();

        var embed = () => Embedder(site, client).EmbedQueryAsync("a", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        (await embed.Should().ThrowAsync<ErrorAnswerException>()).Which.Message.Should()
            .Be($"Embedding endpoint answered 307 with a redirect to 127.0.0.1:{elsewhere.Port}, which doclens does not follow");
        site.Requests.Should().ContainSingle().Which.Should().Contain("\"model\":\"an-embedder\"");
        elsewhere.Connections.Should().Be(0, "the request, its body and its key were sent once, to the endpoint configured");
    }

    /// <summary>
    /// A file that grew past DOCLENS_MAX_FILE_BYTES between the listing and
    /// the read is refused as it is read: the cap is checked against the bytes
    /// the read finds, never only against the size the listing saw.
    /// </summary>
    [Fact]
    public async Task AFileThatGrewPastTheCapSinceItWasListed_IsRefusedWhenItIsRead()
    {
        var root = Path.Combine(Path.GetTempPath(), "doclens-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "grown.md"), "# Small\n");
            var connector = new FileSystemConnector(root, TestConnectors.Settings(maxFileBytes: 1024));
            (await connector.ListAsync(CancellationToken.None)).Items.Should().ContainSingle();
            File.WriteAllText(Path.Combine(root, "grown.md"), "# Grown\n" + new string('x', 4096));

            var fetch = () => connector.FetchAsync("grown.md", CancellationToken.None);

            (await fetch.Should().ThrowAsync<IOException>()).Which.Message.Should()
                .Be("grown.md is more than 1024 bytes (DOCLENS_MAX_FILE_BYTES); it was not read past it");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
