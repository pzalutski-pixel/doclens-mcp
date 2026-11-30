using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// The endpoint embedder: DOCLENS_EMBEDDINGS=endpoint, over the OpenAI-compatible <c>/v1/embeddings</c> shape. Every
/// endpoint here is a canned handler, so no request leaves the process. Its requests are bounded by
/// DOCLENS_TIMEOUT_SECONDS on the one clock, its key travels only over https or to this machine, and what it cannot
/// read is a stated provider failure, never a defect.
/// </summary>
public sealed class OpenAiCompatibleEmbedderTests
{
    /// <summary>A body in a character set nothing reads: the label says one no encoding answers to.</summary>
    private const string BogusCharset = "text/html; charset=bogus";

    /// <summary>A body in a character set .NET names but will not decode: UTF-7.</summary>
    private const string Utf7Charset = "application/json; charset=utf-7";

    private static RequestBound Bound(TimeProvider? time = null) =>
        new(TimeSpan.FromSeconds(30), "DOCLENS_TIMEOUT_SECONDS", time ?? TimeProvider.System);

    private static OpenAiCompatibleEmbedder Embedder(HttpMessageHandler endpoint, string url = "http://localhost:11434", string? key = null,
        RequestBound? bound = null) =>
        new(url, "e", key, bound ?? Bound(), new HttpClient(endpoint), NullLog.Instance);

    /// <summary>One canned answer to every request: a status, a body and its content type; each request's URL, key and body are kept.</summary>
    private sealed class CannedEndpoint : HttpMessageHandler
    {
        private readonly string _body;
        private readonly string _contentType;
        private readonly HttpStatusCode _status;

        public CannedEndpoint(string body, string contentType = "application/json", HttpStatusCode status = HttpStatusCode.OK)
        {
            _body = body;
            _contentType = contentType;
            _status = status;
        }

        public List<string> Urls { get; } = new();

        public List<string?> Authorizations { get; } = new();

        public List<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            Authorizations.Add(request.Headers.Authorization?.ToString());
            Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(_body));
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(_contentType);
            return new HttpResponseMessage(_status) { Content = content };
        }
    }

    /// <summary>An endpoint that answers nothing until the request is cancelled.</summary>
    private sealed class SilentEndpoint : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private const string OneVector = """{"data":[{"index":0,"embedding":[3,4]}]}""";

    /// <summary>The shape has no roles, so a question and a document are both sent as written, and both come back normalized.</summary>
    [Fact]
    public async Task AQuestionAndADocument_AreSentAsWritten_AndComeBackAsUnitVectors()
    {
        var endpoint = new CannedEndpoint(OneVector);
        var embedder = Embedder(endpoint);

        (await embedder.EmbedQueryAsync("how is it drawn", CancellationToken.None)).Should().Equal(0.6f, 0.8f);
        (await embedder.EmbedDocumentsAsync(new[] { "It is drawn small." }, CancellationToken.None)).Should().ContainSingle()
            .Which.Should().Equal(0.6f, 0.8f);
        (await embedder.EmbedDocumentsAsync(Array.Empty<string>(), CancellationToken.None)).Should().BeEmpty();

        endpoint.Bodies.Should().Equal("""{"model":"e","input":["how is it drawn"]}""", """{"model":"e","input":["It is drawn small."]}""");
        (await embedder.TokenCounterAsync(CancellationToken.None)).Should().BeNull("an endpoint's tokenizer is not doclens's to read");
    }

    /// <summary>A request is bounded by DOCLENS_TIMEOUT_SECONDS on the one clock: a clock whose timers have run out ends it at once.</summary>
    [Fact]
    public async Task ARequest_IsBoundedByItsSetting_OnTheOneClock()
    {
        var embed = () => Embedder(new SilentEndpoint(), bound: Bound(new ManualTimeProvider(expired: true)))
            .EmbedQueryAsync("a", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        (await embed.Should().ThrowAsync<TaskCanceledException>()).WithMessage("the request did not answer within 30 seconds (DOCLENS_TIMEOUT_SECONDS)");
    }

    /// <summary>The call's own cancellation stays the call's: a request the caller cancelled is not said to have timed out.</summary>
    [Fact]
    public async Task ARequestTheCallCancelled_IsTheCallsCancellation()
    {
        using var call = new CancellationTokenSource();
        var pending = Embedder(new SilentEndpoint(), bound: Bound(new ManualTimeProvider())).EmbedQueryAsync("a", call.Token);

        await call.CancelAsync();

        var act = () => pending.WaitAsync(TimeSpan.FromSeconds(20));
        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Message.Should().NotContain("DOCLENS_TIMEOUT_SECONDS");
    }

    [Theory]
    [InlineData("http://localhost:11434", "http://localhost:11434/v1/embeddings")]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1/embeddings")]
    [InlineData("http://localhost:11434/v1/", "http://localhost:11434/v1/embeddings")]
    [InlineData("http://localhost:8080/openai", "http://localhost:8080/openai/v1/embeddings")]
    public async Task V1IsAppended_OnlyWhenTheEndpointDoesNotAlreadyHaveIt(string configured, string asked)
    {
        var endpoint = new CannedEndpoint(OneVector);

        await Embedder(endpoint, configured).EmbedQueryAsync("text", CancellationToken.None);

        endpoint.Urls.Should().Equal(asked);
    }

    [Fact]
    public async Task AnErrorBody_IsQuotedToThreeHundredCharacters()
    {
        var embed = () => Embedder(new CannedEndpoint(new string('x', 400), "text/plain", HttpStatusCode.BadGateway))
            .EmbedQueryAsync("text", CancellationToken.None);
        (await embed.Should().ThrowAsync<HttpRequestException>())
            .Which.Message.Should().Be($"Embedding endpoint returned 502: {new string('x', 300)}…");

        // A short body is passed through whole, with no ellipsis.
        var short_ = () => Embedder(new CannedEndpoint("no such model", "text/plain", HttpStatusCode.NotFound))
            .EmbedQueryAsync("text", CancellationToken.None);
        (await short_.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should().Be("Embedding endpoint returned 404: no such model");
    }

    /// <summary>
    /// The index names the input a vector belongs to: one outside the request names none, and two vectors claiming
    /// one input leave no telling which is right, so each of those slots is unusable, and never another text's vector.
    /// </summary>
    [Theory]
    [InlineData("""{"data":[{"index":2,"embedding":[3,4]},{"index":0,"embedding":[3,4]}]}""", true, false)]
    [InlineData("""{"data":[{"index":0,"embedding":[3,4]},{"index":0,"embedding":[0,5]}]}""", false, false)]
    [InlineData("""{"data":[{"index":-1,"embedding":[3,4]},{"index":1,"embedding":[0,5]}]}""", false, true)]
    public async Task AVectorWithNoSlotOfItsOwn_IsUnusable_NotACrash(string body, bool first, bool second)
    {
        var vectors = await Embedder(new CannedEndpoint(body)).EmbedDocumentsAsync(new[] { "first", "second" }, CancellationToken.None);

        vectors.Length.Should().Be(2, "one slot per input, always");
        (vectors[0] != null, vectors[1] != null).Should().Be((first, second));
    }

    /// <summary>
    /// The composition gives the embedder and the downloads one HTTP client: each request carries the embedder's key
    /// as its own bearer token, an embedder with no key sends none, and nothing is set on the client they share.
    /// </summary>
    [Fact]
    public async Task EachRequest_CarriesItsOwnKey_AndTheSharedClientNone()
    {
        var endpoint = new CannedEndpoint(OneVector);
        using var http = new HttpClient(endpoint);

        await new OpenAiCompatibleEmbedder("http://localhost:11434", "e", "sk-k", Bound(), http, NullLog.Instance)
            .EmbedQueryAsync("only", CancellationToken.None);
        await new OpenAiCompatibleEmbedder("http://localhost:11434", "e", null, Bound(), http, NullLog.Instance)
            .EmbedQueryAsync("only", CancellationToken.None);

        endpoint.Authorizations.Should().Equal("Bearer sk-k", null);
        http.DefaultRequestHeaders.Authorization.Should().BeNull("the shared client carries no one's key");
    }

    /// <summary>
    /// Each envelope the embedder cannot read is a stated provider failure: no list of vectors, an item that is null,
    /// a vector that is null, a character set nothing reads or .NET will not decode, more vectors than were asked for.
    /// None raises NullReferenceException or InvalidOperationException.
    /// </summary>
    [Theory]
    [InlineData("""{"data":null}""", "application/json")]
    [InlineData("""{"data":[null]}""", "application/json")]
    [InlineData("""{"data":[{"index":0,"embedding":null}]}""", "application/json")]
    [InlineData("""{"data":[{"index":0,"embedding":[3,4]}]}""", BogusCharset)]
    [InlineData("""{"data":[{"index":0,"embedding":[3,4]}]}""", Utf7Charset)]
    [InlineData("""{"data":[{"index":0,"embedding":[3,4]},{"index":1,"embedding":[3,4]}]}""", "application/json")]
    public async Task AnEnvelopeItCannotRead_IsAStatedProviderFailure(string body, string contentType)
    {
        var act = () => Embedder(new CannedEndpoint(body, contentType)).EmbedQueryAsync("only", CancellationToken.None);

        var failure = (await act.Should().ThrowAsync<ProviderException>()).Which;
        failure.Message.Should().StartWith("Embedding endpoint ");
    }

    /// <summary>A vector with a component past float's range has no direction to take and is unusable, as a zero one is.</summary>
    [Fact]
    public async Task AVectorWithAComponentPastFloatsRange_IsUnusable()
    {
        (await Embedder(new CannedEndpoint("""{"data":[{"index":0,"embedding":[1e39,1]}]}""")).EmbedQueryAsync("only", CancellationToken.None))
            .Should().BeNull("a component that is no finite float leaves the vector no direction");
    }

    /// <summary>Finite components whose squares overflow a float are still a direction: the norm is taken in double.</summary>
    [Theory]
    [InlineData("[3e38,3e38]", 0.70710677f, 0.70710677f)]
    [InlineData("[1e20,1]", 1f, 0f)]
    public async Task AVectorWhoseSquaresOverflowAFloat_IsItsUnitVector(string embedding, float x, float y)
    {
        var vector = await Embedder(new CannedEndpoint($$"""{"data":[{"index":0,"embedding":{{embedding}}}]}"""))
            .EmbedQueryAsync("only", CancellationToken.None);

        vector.Should().NotBeNull();
        vector![0].Should().BeApproximately(x, 1e-6f);
        vector[1].Should().BeApproximately(y, 1e-6f);
    }

    [Fact]
    public void AUnitVector_IsTheDirection_OrNothing()
    {
        UnitVector.Of(new[] { 3f, 4f }).Should().Equal(0.6f, 0.8f);
        UnitVector.Of(new float[] { 0f, 0f, 0f }).Should().BeNull("a zero vector has no direction");
        UnitVector.Of(Array.Empty<float>()).Should().BeNull();
        UnitVector.Of(new[] { float.NaN, 1f }).Should().BeNull();
    }

    /// <summary>The key travels on every request, so plain http is allowed only to this machine.</summary>
    [Fact]
    public void APlainHttpEndpointOffThisMachine_IsRefused_AndALocalOneIsNot()
    {
        var refused = () => Embedder(new CannedEndpoint(OneVector), "http://api.example.com", "sk-secret");
        refused.Should().Throw<ArgumentException>().WithMessage(
            "DOCLENS_EMBED_ENDPOINT must use https: http sends the credential in the clear (got http://api.example.com/). "
            + "Only localhost, 127.0.0.1 and ::1 may use http.");

        Embedder(new CannedEndpoint(OneVector), "http://127.0.0.1:11434").Name.Should().Be("e");
        Embedder(new CannedEndpoint(OneVector), "https://api.example.com/v1", "sk-secret").Name.Should().Be("e");
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost:11434")]
    [InlineData("ftp://files.example.com")]
    public void AnEndpointThatIsNotAnHttpUrl_IsRefusedWithWhatWasConfigured(string configured)
    {
        var act = () => Embedder(new CannedEndpoint(OneVector), configured);

        act.Should().Throw<ArgumentException>().WithMessage($"DOCLENS_EMBED_ENDPOINT must be an absolute http(s) URL (got {configured})");
    }

    [Theory]
    [InlineData("http://localhost", true)]
    [InlineData("http://127.1", true, "127.0.0.1")]
    [InlineData("http://[::1]:8080", true, "[::1]")]
    [InlineData("http://127.0.0.1.evil.com", false, "127.0.0.1.evil.com")]
    [InlineData("http://localhost@evil-host/v1", false, "evil-host")]
    [InlineData("http://0.0.0.0", false, "0.0.0.0")]
    public void TheLoopbackRule_IsReadOffTheHost_NotOffTheText(string endpoint, bool allowed, string? host = null)
    {
        var uri = new Uri(endpoint);
        if (host != null)
            uri.Host.Should().Be(host, "the host is what the rule is applied to");
        EndpointPolicy.IsLoopback(uri.Host).Should().Be(allowed);
        if (allowed)
            EndpointPolicy.Problem(uri, "DOCLENS_EMBED_ENDPOINT").Should().BeNull();
        else
            EndpointPolicy.Problem(uri, "DOCLENS_EMBED_ENDPOINT").Should().StartWith("DOCLENS_EMBED_ENDPOINT must use https:");
    }

    /// <summary>
    /// Vectors are kept under the endpoint and the model: another server or another model is another identity, and a
    /// credential in the URL is no part of it. health_check shows the endpoint without that credential.
    /// </summary>
    [Fact]
    public void TheIdentity_IsTheEndpointAndTheModel_WithoutCredentials()
    {
        var plain = Embedder(new CannedEndpoint(OneVector), "https://site.example.com/v1");
        var withUser = Embedder(new CannedEndpoint(OneVector), "https://api-token@site.example.com/v1");
        var other = Embedder(new CannedEndpoint(OneVector), "https://other.example.com/v1");

        withUser.Identity.Should().Be(plain.Identity);
        other.Identity.Should().NotBe(plain.Identity);
        new OpenAiCompatibleEmbedder("https://site.example.com/v1", "f", null, Bound(), new HttpClient(), NullLog.Instance).Identity
            .Should().NotBe(plain.Identity);
        withUser.Report().Should().Be(new ModelReport("endpoint", "e", plain.Identity, null, ModelStates.Endpoint,
            "https://site.example.com/v1", null, null, null));
    }
}
