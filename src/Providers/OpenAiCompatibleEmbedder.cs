using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DocLensMcp.Providers;

/// <summary>
/// Embeddings over the OpenAI-compatible <c>/v1/embeddings</c> shape, which Ollama, LM Studio, vLLM, OpenRouter,
/// Azure and others serve. Configured by DOCLENS_EMBED_ENDPOINT, DOCLENS_EMBED_MODEL and DOCLENS_EMBED_API_KEY. The
/// shape has no roles, so a question and a document are both sent as written; vectors are normalized before they
/// are returned.
/// </summary>
internal sealed class OpenAiCompatibleEmbedder : IEmbedder
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly RequestBound _bound;
    private readonly ILog _log;

    public string Name { get; }

    /// <summary>The endpoint, without its credentials, and the model: another server or model never shares its vectors.</summary>
    public string Identity { get; }

    /// <summary>
    /// Every request is bounded by <paramref name="bound"/> and the call's token, never by the client's own timeout.
    /// <paramref name="http"/> is shared, so the key goes on each request and nothing is set on the client.
    /// </summary>
    public OpenAiCompatibleEmbedder(string endpoint, string model, string? apiKey, RequestBound bound, HttpClient http, ILog log)
    {
        _endpoint = OpenAiCompatibleHttp.Endpoint(endpoint);
        Name = model;
        Identity = ContentHash.Of($"endpoint\n{EndpointPolicy.WithoutCredentials(_endpoint)}\n{model}");
        _bound = bound;
        _log = log;
        _http = http;
        _authorization = OpenAiCompatibleHttp.Bearer(apiKey);
    }

    public async Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken) =>
        (await EmbedAsync(new[] { question }, cancellationToken))[0];

    public Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        EmbedAsync(texts, cancellationToken);

    public Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken) => Task.FromResult<IModelTokenCounter?>(null);

    public ModelReport Report() =>
        new("endpoint", Name, Identity, null, ModelStates.Endpoint, EndpointPolicy.WithoutCredentials(_endpoint), null, null, null);

    private async Task<float[]?[]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return Array.Empty<float[]?>();
        var url = OpenAiCompatibleHttp.Url(_endpoint, "embeddings");
        var parsed = await _bound.RunAsync(async token =>
        {
            using var response = await OpenAiCompatibleHttp.PostAsync(_http, url, new EmbeddingRequest(Name, texts), _authorization, token);
            if (!response.IsSuccessStatusCode)
                throw await OpenAiCompatibleHttp.RefusedAsync("Embedding endpoint", response, token);
            return await OpenAiCompatibleHttp.ReadJsonAsync<EmbeddingResponse>(response.Content, "Embedding endpoint", _jsonOptions, token);
        }, cancellationToken);
        if (parsed.Data is not { } data)
            throw new ProviderException("Embedding endpoint returned no list of vectors");
        if (data.Count != texts.Count)
            throw new ProviderException($"Embedding endpoint returned {data.Count} vectors for {texts.Count} inputs");
        var result = new float[]?[texts.Count];
        var described = new HashSet<int>();
        foreach (var item in data)
        {
            // An item that is null, or that holds no vector, is an envelope no reader can use, not a vector that is unusable.
            if (item is null)
                throw new ProviderException("Embedding endpoint returned an item that is null");
            if (item.Embedding is not { } embedding)
                throw new ProviderException($"Embedding endpoint returned no embedding for input {item.Index}");

            // An index outside the request names an input doclens never sent, so the vector has no slot and is
            // unusable. The input nothing described stays null, with no usable vector.
            if (item.Index < 0 || item.Index >= result.Length)
            {
                _log.Warn($"embeddings: {Name} returned index {item.Index} for a request of {texts.Count}; the vector is unusable");
                continue;
            }

            // Two vectors name one input, so one came from another text and nothing says which; keeping either
            // could give a passage another passage's vector, so the slot goes back to null.
            if (!described.Add(item.Index))
            {
                _log.Warn($"embeddings: {Name} described input {item.Index} twice; both vectors are unusable");
                result[item.Index] = null;
                continue;
            }
            result[item.Index] = UnitVector.Of(embedding);
        }
        return result;
    }

    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record EmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input);

    private sealed class EmbeddingResponse
    {
        [JsonPropertyName("data")] public List<EmbeddingItem?>? Data { get; set; }
    }

    private sealed class EmbeddingItem
    {
        [JsonPropertyName("index")] public int Index { get; set; }
        [JsonPropertyName("embedding")] public float[]? Embedding { get; set; }
    }
}
