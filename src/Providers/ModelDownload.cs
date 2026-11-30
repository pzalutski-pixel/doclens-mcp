using System.Net;
using System.Net.Http.Headers;

namespace DocLensMcp.Providers;

/// <summary>Where a download stands: the bytes of the file on disk so far, and the whole file's size.</summary>
internal readonly record struct DownloadProgress(long Bytes, long TotalBytes);

/// <summary>
/// Moves one model file's bytes from its pinned URL into a partial file, continuing from the bytes already there.
/// Every wait is bounded on the one clock: a request that sends no headers, or a body that sends nothing, for
/// <see cref="StallLimit"/> is given up, and the next download resumes where it stopped.
/// </summary>
internal sealed class ModelDownload
{
    /// <summary>How long a request may send nothing before it is given up.</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The most redirects one request follows. A pinned resolve URL on huggingface.co answers 302 with the file's
    /// place on Hugging Face's CDN, a host under hf.co (such as us.aws.cdn.hf.co) that serves the
    /// bytes and honours a byte range; a renamed repository first answers with a redirect on huggingface.co itself.
    /// So a request follows at most two, each over https to huggingface.co or a host under hf.co, and no other.
    /// </summary>
    public const int MaxRedirects = 2;

    private const int ChunkBytes = 81920;

    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public ModelDownload(HttpClient http, TimeProvider time)
    {
        _http = http;
        _time = time;
    }

    /// <summary>
    /// The one HTTP client the model providers share: it keeps no cookies, follows no redirect itself (a download
    /// follows only the ones <see cref="IsHuggingFace"/> allows), and has no timeout of its own, since every request
    /// is bounded on the one clock instead.
    /// </summary>
    public static HttpClient Client() =>
        new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

    /// <summary>Whether a redirect may be followed: https, to huggingface.co or a host under hf.co.</summary>
    public static bool IsHuggingFace(Uri location) =>
        location.Scheme == Uri.UriSchemeHttps
        && (location.Host == "huggingface.co" || location.Host == "hf.co" || location.Host.EndsWith(".hf.co", StringComparison.Ordinal));

    /// <summary>
    /// Fills <paramref name="partial"/> with the profile's file: from where it ends when the server honours the
    /// range, from the start when it sends the whole file. Reports progress after each chunk written. The file
    /// ends whole, at <see cref="ModelProfile.Bytes"/>, or the call throws and the bytes written so far stay for
    /// the next call to resume.
    /// </summary>
    public async Task FetchAsync(ModelProfile profile, string partial, Action<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        var have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (have > profile.Bytes)
        {
            File.Delete(partial);
            have = 0;
        }
        progress(new DownloadProgress(have, profile.Bytes));
        if (have == profile.Bytes)
            return;

        using var response = await RangeFromAsync(profile, have, cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK)
            have = 0;
        await using var file = new FileStream(partial, have == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None,
            ChunkBytes, FileOptions.Asynchronous);
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var chunk = new byte[ChunkBytes];
        while (true)
        {
            var read = await ReadAsync(body, chunk, profile, cancellationToken);
            if (read == 0)
                break;
            if (have + read > profile.Bytes)
                throw new HttpRequestException($"{profile.FileName} came longer than its profile's {profile.Bytes} bytes; it was not kept");
            await file.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            have += read;
            progress(new DownloadProgress(have, profile.Bytes));
        }
        if (have != profile.Bytes)
            throw new HttpRequestException($"{profile.FileName} stopped at {have} of {profile.Bytes} bytes; downloading again resumes it");
    }

    /// <summary>
    /// The answer to a request for the file from byte <paramref name="from"/>: 206 with the rest, or 200 with the
    /// whole file from a server that ignores the range. A range the server cannot satisfy is asked again from the
    /// start; any other answer is an error naming its status.
    /// </summary>
    private async Task<HttpResponseMessage> RangeFromAsync(ModelProfile profile, long from, CancellationToken cancellationToken)
    {
        var response = await GetAsync(profile, from, cancellationToken);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && from > 0)
        {
            response.Dispose();
            response = await GetAsync(profile, 0, cancellationToken);
        }
        if (response.StatusCode == HttpStatusCode.OK
            || (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == from))
            return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException($"{profile.FileName}: {Host(profile.Url)} answered {(int)status} {status}", null, status);
    }

    /// <summary>One GET, following the redirects <see cref="IsHuggingFace"/> allows, bounded by <see cref="StallLimit"/> until the headers are in.</summary>
    private async Task<HttpResponseMessage> GetAsync(ModelProfile profile, long from, CancellationToken cancellationToken)
    {
        var uri = new Uri(profile.Url);
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (from > 0)
                request.Headers.Range = new RangeHeaderValue(from, null);
            using var stall = new CancellationTokenSource(StallLimit, _time);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token);
            }
            catch (OperationCanceledException ex) when (stall.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw Stalled(profile, uri, ex);
            }
            if ((int)response.StatusCode is < 300 or >= 400)
                return response;
            var location = response.Headers.Location;
            response.Dispose();
            var next = location == null ? null : location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (next == null || redirects >= MaxRedirects || !IsHuggingFace(next))
                throw new HttpRequestException($"{profile.FileName}: {uri.Host} redirected to {next?.Host ?? "a location it did not name"}, "
                    + "which is not a Hugging Face host doclens follows");
            uri = next;
        }
    }

    /// <summary>One read of the body, bounded by <see cref="StallLimit"/>.</summary>
    private async Task<int> ReadAsync(Stream body, byte[] chunk, ModelProfile profile, CancellationToken cancellationToken)
    {
        using var stall = new CancellationTokenSource(StallLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
        try
        {
            return await body.ReadAsync(chunk, either.Token);
        }
        catch (OperationCanceledException ex) when (stall.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw Stalled(profile, new Uri(profile.Url), ex);
        }
    }

    private static TimeoutException Stalled(ModelProfile profile, Uri uri, Exception inner) =>
        new($"{profile.FileName}: {uri.Host} sent nothing for {StallLimit.TotalSeconds:0} seconds; downloading again resumes it", inner);

    private static string Host(string url) => new Uri(url).Host;
}
