using System.Net;
using System.Net.Http.Headers;

namespace DocLensMcp.Tests;

/// <summary>
/// Hugging Face, answered from memory: a resolve URL on huggingface.co redirects to a host on its CDN, which serves
/// the file's bytes and honours a byte range unless told not to. Every request is recorded with its range. A test
/// that needs another answer gives <see cref="Answer"/>.
/// </summary>
internal sealed class FakeModelServer : HttpMessageHandler
{
    public const string Cdn = "https://us.aws.cdn.hf.co/xet-bridge-us/0123/tiny";

    public FakeModelServer(byte[] file)
    {
        File = file;
    }

    /// <summary>The bytes the CDN serves.</summary>
    public byte[] File { get; set; }

    public bool HonoursRange { get; init; } = true;

    /// <summary>Where huggingface.co redirects a resolve URL to.</summary>
    public string RedirectTo { get; init; } = Cdn;

    /// <summary>An answer in place of the usual ones.</summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Answer { get; init; }

    public List<(Uri Uri, string? Range)> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
            Requests.Add((request.RequestUri!, request.Headers.Range?.ToString()));
        if (Answer != null)
            return await Answer(request, cancellationToken);
        if (request.RequestUri!.Host == "huggingface.co")
            return Redirect(RedirectTo);
        var from = request.Headers.Range?.Ranges.First().From ?? 0;
        if (!HonoursRange || from == 0)
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File) };
        if (from >= File.Length)
            return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
        var content = new ByteArrayContent(File[(int)from..]);
        content.Headers.ContentRange = new ContentRangeHeaderValue(from, File.Length - 1, File.Length);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }

    public static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }
}

/// <summary>A body that sends its first bytes and then nothing, until the read is cancelled.</summary>
internal sealed class StallingBody : Stream
{
    private readonly byte[] _first;
    private bool _sent;

    public StallingBody(byte[] first)
    {
        _first = first;
    }

    /// <summary>Done when a read is waiting on bytes that never come.</summary>
    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!_sent)
        {
            _sent = true;
            _first.CopyTo(buffer);
            return _first.Length;
        }
        Waiting.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
