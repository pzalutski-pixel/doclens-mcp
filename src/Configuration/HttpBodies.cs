namespace DocLensMcp.Configuration;

/// <summary>
/// Reads another system's answers to a bound: a body is read as it arrives, to at most 16 MiB for a model's
/// answer or 64 KiB for an error body, and nothing past that is read. The embedding endpoint's client follows no
/// redirect, so a request and its credential go only to the configured endpoint.
/// </summary>
internal static class HttpBodies
{
    /// <summary>The most of a model's answer that is read: 16 MiB, far past any embedding answer a request asks for.</summary>
    public const long ModelAnswerBytes = 16L * 1024 * 1024;

    /// <summary>The most of an error body that is read: enough for any error envelope, and the first 300 characters are what a failure quotes.</summary>
    public const int ErrorBodyBytes = 64 * 1024;

    /// <summary>How much one read of a body takes.</summary>
    private const int ChunkBytes = 81920;

    /// <summary>
    /// The body's bytes when it is at most <paramref name="cap"/> bytes long, or null when its stated length
    /// or a read one byte past the cap shows it is longer; nothing more of it is then read.
    /// </summary>
    public static async Task<byte[]?> ReadAtMostAsync(HttpContent content, long cap, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > cap)
            return null;
        var (bytes, whole) = await ReadAsync(content, cap + 1, cancellationToken);
        return whole && bytes.Length <= cap ? bytes : null;
    }

    /// <summary>The first <paramref name="cap"/> bytes of a body, however long it is: what an error body is quoted and read from.</summary>
    public static async Task<byte[]> ReadHeadAsync(HttpContent content, int cap, CancellationToken cancellationToken) =>
        (await ReadAsync(content, cap, cancellationToken)).Bytes;

    /// <summary>
    /// Where an answer that is a redirect (a 3xx) points — the host and port of
    /// its location, never its path, query or userinfo — or null when the
    /// answer is no redirect. A location relative to the request is the
    /// request's own host.
    /// </summary>
    public static string? RedirectedTo(HttpResponseMessage response)
    {
        if ((int)response.StatusCode is < 300 or >= 400)
            return null;
        var location = response.Headers.Location;
        if (location == null)
            return "a location it does not name";
        return location.IsAbsoluteUri ? location.Authority : response.RequestMessage?.RequestUri?.Authority ?? "the host it was asked";
    }

    /// <summary>Up to <paramref name="limit"/> bytes of a body as it arrives, and whether that was the whole of it.</summary>
    private static async Task<(byte[] Bytes, bool Whole)> ReadAsync(HttpContent content, long limit, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var held = new MemoryStream();
        var chunk = new byte[ChunkBytes];
        while (held.Length < limit)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit - held.Length)), cancellationToken);
            if (read == 0)
                return (held.ToArray(), true);
            held.Write(chunk, 0, read);
        }
        return (held.ToArray(), false);
    }
}
