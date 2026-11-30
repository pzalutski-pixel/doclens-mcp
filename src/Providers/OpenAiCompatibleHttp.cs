using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace DocLensMcp.Providers;

/// <summary>
/// How doclens talks to an OpenAI-compatible server: which URL a request goes to, how the key travels, and how an
/// answer, or a refusal, is read within its bounds.
/// </summary>
internal static class OpenAiCompatibleHttp
{
    /// <summary>The setting the embedding client reads its base URL from.</summary>
    public const string EndpointSetting = "DOCLENS_EMBED_ENDPOINT";

    /// <summary>
    /// The configured base URL, trimmed, or a configuration error. The client sends DOCLENS_EMBED_API_KEY as a bearer
    /// token, so the endpoint must use https unless it is loopback, as <see cref="EndpointPolicy"/> rules. Its
    /// constructor checks it, so a provider with an endpoint doclens will not use never comes up.
    /// </summary>
    public static string Endpoint(string endpoint)
    {
        var trimmed = endpoint.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException($"{EndpointSetting} must be an absolute http(s) URL (got {LogText.Redact(endpoint)})");
        }
        EndpointPolicy.RequireHttpsUnlessLoopback(uri, EndpointSetting);
        return trimmed;
    }

    /// <summary>An endpoint configured with its own <c>/v1</c> keeps it; anything else gets one.</summary>
    public static string Url(string endpoint, string path) =>
        endpoint.EndsWith("/v1", StringComparison.Ordinal) ? endpoint + "/" + path : endpoint + "/v1/" + path;

    /// <summary>DOCLENS_EMBED_API_KEY as the bearer token every request carries, or none when no key is set.</summary>
    public static AuthenticationHeaderValue? Bearer(string? apiKey) =>
        string.IsNullOrEmpty(apiKey) ? null : new AuthenticationHeaderValue("Bearer", apiKey);

    /// <summary>
    /// One POST of <paramref name="body"/> as JSON, with the key on the request because the HTTP client is shared
    /// with the model downloads. It returns once the headers are in, so the caller reads the body within a bound.
    /// </summary>
    public static async Task<HttpResponseMessage> PostAsync<T>(HttpClient http, string url, T body, AuthenticationHeaderValue? authorization,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = authorization;
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>An error body can be a whole HTML page; the first 300 characters are what diagnoses one.</summary>
    public static string ErrorBody(string body) => body.Length <= 300 ? body : body[..300] + "…";

    /// <summary>
    /// The exception for a non-success answer: the endpoint, the status and the start of the body, quoted without URL
    /// credentials, with the status carried on it.
    /// Only the first 64 KiB is read, in its labelled charset or else as lossy UTF-8 with the label named; a redirect is not followed, only its host named.
    /// </summary>
    public static async Task<ErrorAnswerException> RefusedAsync(string endpoint, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (HttpBodies.RedirectedTo(response) is { } elsewhere)
            return new ErrorAnswerException($"{endpoint} answered {(int)response.StatusCode} with a redirect to {elsewhere}, which doclens does not follow",
                response.StatusCode);
        var bytes = await HttpBodies.ReadHeadAsync(response.Content, HttpBodies.ErrorBodyBytes, cancellationToken);
        var charset = response.Content.Headers.ContentType?.CharSet;
        var encoding = charset == null ? Encoding.UTF8 : EncodingOf(charset);
        var read = encoding == null && charset != null ? $", in a character set nothing reads ({QuotedText.Of(charset)}), read as UTF-8" : "";
        var body = (encoding ?? Encoding.UTF8).GetString(bytes);
        return new ErrorAnswerException($"{endpoint} returned {(int)response.StatusCode}{read}: {ErrorBody(LogText.Redact(body))}", response.StatusCode);
    }

    /// <summary>
    /// The body read as the JSON it promised, or a provider failure when it is not JSON, is JSON <c>null</c>, carries a
    /// charset label nothing decodes, or passes 16 MiB, past which it is not read. <paramref name="endpoint"/> names the
    /// endpoint in the failure, such as "Embedding endpoint".
    /// </summary>
    public static async Task<T> ReadJsonAsync<T>(HttpContent content, string endpoint, JsonSerializerOptions options,
        CancellationToken cancellationToken) where T : class
    {
        if (content.Headers.ContentType?.CharSet is { } charset && EncodingOf(charset) == null)
            throw new ProviderException($"{endpoint} answered in a character set nothing reads ({QuotedText.Of(charset)})");
        var bytes = await HttpBodies.ReadAtMostAsync(content, HttpBodies.ModelAnswerBytes, cancellationToken)
                    ?? throw new ProviderException($"{endpoint} answered more than 16 MiB; the answer was not read past it");
        // The bytes read, labelled as they came, so they are decoded exactly as the answer would have been.
        using var read = new ByteArrayContent(bytes);
        read.Headers.ContentType = content.Headers.ContentType;
        return await read.ReadFromJsonAsync<T>(options, cancellationToken)
               ?? throw new ProviderException($"{endpoint} returned an empty body");
    }

    /// <summary>
    /// The encoding a charset label names, with one pair of surrounding quotes removed as the JSON reader does, or
    /// null when nothing decodes it: an unknown name, or one .NET knows but will not decode, such as UTF-7.
    /// </summary>
    private static Encoding? EncodingOf(string charset)
    {
        var name = charset.Length > 2 && charset[0] == '"' && charset[^1] == '"' ? charset[1..^1] : charset;
        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
