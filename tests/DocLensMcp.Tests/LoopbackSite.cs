using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DocLensMcp.Tests;

/// <summary>
/// A site on 127.0.0.1 only, for the few tests that exercise the real HTTP handler between
/// doclens and a server: whether a redirect is followed, how much of an answer is read. It reads
/// each request's head and body and answers with what the test scripted; every wait it makes ends
/// when it is disposed, which stops the listener and ends whatever it is still serving.
/// </summary>
internal sealed class LoopbackSite : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
    private int _connections;

    /// <summary>
    /// Starts serving: each connection's request is read whole and then handed
    /// to <paramref name="answer"/> with the stream to write the answer to.
    /// </summary>
    public LoopbackSite(Func<string, Stream, CancellationToken, Task> answer)
    {
        _listener.Start();
        _serving = ServeAsync(answer, _stop.Token);
    }

    /// <summary>A site that accepts connections and answers none of them: whatever reaches it is counted.</summary>
    public static LoopbackSite Silent() => new((_, _, token) => Task.Delay(Timeout.Infinite, token));

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string Origin => $"http://127.0.0.1:{Port}";

    /// <summary>How many connections reached the site.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>Every request the site read, head and body, in the order they came.</summary>
    public List<string> Requests { get; } = new();

    /// <summary>An answer's head: the status line, the headers given and an end of headers.</summary>
    public static byte[] Head(string status, params string[] headers) =>
        Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n" + string.Concat(headers.Select(h => h + "\r\n")) + "\r\n");

    /// <summary>
    /// Writes <paramref name="bytes"/> bytes of <paramref name="fill"/> and then
    /// holds the connection open without a word more until the client lets it
    /// go or the token ends: an answer that has not finished, which a reader
    /// that waits for its end waits on for as long as its bound allows.
    /// </summary>
    public static async Task WriteAndHoldAsync(Stream stream, long bytes, byte fill, CancellationToken token)
    {
        var chunk = new byte[64 * 1024];
        Array.Fill(chunk, fill);
        try
        {
            for (var left = bytes; left > 0; left -= chunk.Length)
                await stream.WriteAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, left)), token);
            await stream.FlushAsync(token);
            // The client closing its end is a read that returns nothing.
            await stream.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, token);
        }
        catch (IOException)
        {
            // The client stopped reading and closed the connection: the answer is over.
        }
    }

    private async Task ServeAsync(Func<string, Stream, CancellationToken, Task> answer, CancellationToken token)
    {
        var served = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(token);
                Interlocked.Increment(ref _connections);
                served.Add(ServeOneAsync(client, answer, token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The site was stopped.
        }
        await Task.WhenAll(served.Select(s => s.ContinueWith(_ => { }, TaskScheduler.Default)));
    }

    private async Task ServeOneAsync(TcpClient client, Func<string, Stream, CancellationToken, Task> answer, CancellationToken token)
    {
        using var _ = client;
        var stream = client.GetStream();
        var request = await ReadRequestAsync(stream, token);
        lock (Requests)
            Requests.Add(request);
        await answer(request, stream, token);
    }

    /// <summary>The request's head and, when it says how long its body is, the body.</summary>
    private static async Task<string> ReadRequestAsync(Stream stream, CancellationToken token)
    {
        var buffer = new List<byte>();
        var one = new byte[4096];
        int end;
        while ((end = IndexOfEnd(buffer)) < 0)
        {
            var n = await stream.ReadAsync(one, token);
            if (n == 0)
                return Encoding.ASCII.GetString(buffer.ToArray());
            buffer.AddRange(one.AsSpan(0, n).ToArray());
        }
        var head = Encoding.ASCII.GetString(buffer.ToArray(), 0, end);
        var length = head.Split("\r\n").Select(l => l.Split(':', 2)).Where(p => p.Length == 2
                && p[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
        while (buffer.Count < end + 4 + length)
        {
            var n = await stream.ReadAsync(one, token);
            if (n == 0)
                break;
            buffer.AddRange(one.AsSpan(0, n).ToArray());
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static int IndexOfEnd(List<byte> buffer)
    {
        for (var i = 0; i + 3 < buffer.Count; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        // What the site was still serving ends with the token; the wait for it is bounded.
        _serving.Wait(TimeSpan.FromSeconds(10));
        _stop.Dispose();
    }
}
