using System.Text;
using System.Text.Json;

namespace DocLensMcp.Protocol;

/// <summary>
/// The stdio pipe: one JSON-RPC message per line in, one per line out, until stdin reaches EOF or the server
/// is asked to stop. It owns the stream encoding and the read loop and knows nothing of methods or tools.
/// </summary>
internal sealed class StdioTransport
{
    private readonly ILog _log;

    public StdioTransport(ILog log)
    {
        _log = log;
    }

    /// <summary>Serves requests on stdin/stdout until stdin closes or <paramref name="stopping"/> is cancelled.</summary>
    public async Task RunAsync(Func<string, Task<object?>> handleRequestAsync, CancellationToken stopping)
    {
        // The wire is UTF-8. Console.In/Out would use the Windows console code page (437 by default),
        // which turns every non-ASCII character into '?' or '.', so the streams are wrapped
        // explicitly, without a BOM.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var reader = new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: true);
        using var writer = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false };
        await RunAsync(reader, writer, handleRequestAsync, stopping);
    }

    /// <summary>
    /// The loop over any pair of streams, testable without a process. A request that throws is
    /// answered with a JSON-RPC internal error for its id and the loop keeps serving; a notification
    /// that throws is only logged. Once <paramref name="stopping"/> is cancelled the loop ends: at once
    /// while it waits for a line, and after the answer while a request is in progress.
    /// </summary>
    internal async Task RunAsync(TextReader reader, TextWriter writer, Func<string, Task<object?>> handleRequestAsync,
        CancellationToken stopping)
    {
        // One message per line, and the line ending is the framing, not the platform's.
        writer.NewLine = "\n";
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stopping.Register(() => stopped.TrySetResult());

        while (!stopping.IsCancellationRequested)
        {
            // The read is outside the loop's catch on purpose. EOF reads null; a broken pipe throws
            // on every read, so retrying would spin at full speed with the client gone and the
            // index still open. A failed read ends the loop, and the caller closes what it opened.
            // A console's stdin does not end a pending read when told to, so a stop is raced against the
            // read, which is then left behind.
            string? line;
            try
            {
                var read = reader.ReadLineAsync(stopping).AsTask();
                await Task.WhenAny(read, stopped.Task);
                if (stopping.IsCancellationRequested)
                    break;
                line = await read;
            }
            catch (Exception ex)
            {
                _log.Error($"Error reading stdin, shutting down: {LogText.Redact(ex.ToString())}");
                break;
            }
            if (line == null)
            {
                _log.Info("Received EOF on stdin, shutting down");
                break;
            }
            if (string.IsNullOrWhiteSpace(line))
                continue;

            try
            {
                // A request line is a caller's payload: traced only at Debug, redacted, and cut to a
                // length that still shows the method and the id.
                if (_log.IsEnabled(LogLevel.Debug))
                    _log.Debug($"Received request: {LogText.Trace(line)}");
                var response = await handleRequestAsync(line);
                if (response != null)
                {
                    var responseJson = JsonSerializer.Serialize(response, Json.WireOptions);
                    // The answer to a call in progress is written whole, even once the server is asked to stop.
                    await writer.WriteLineAsync(responseJson);
                    await writer.FlushAsync(CancellationToken.None);
                    if (_log.IsEnabled(LogLevel.Debug))
                        _log.Debug($"Sent response: {LogText.Trace(responseJson)}");
                }
            }
            catch (Exception ex)
            {
                _log.Error($"Error in main loop: {LogText.Redact(ex.ToString())}");
                await AnswerWithInternalErrorAsync(writer, line, ex);
            }
        }
    }

    /// <summary>
    /// Answers a request whose handling threw with an internal error, since its client waits for
    /// exactly one answer per id. The message names the exception type, never the stack, which
    /// belongs on stderr. A notification is not answered, as JSON-RPC 2.0 §4.3 requires.
    /// </summary>
    private async Task AnswerWithInternalErrorAsync(TextWriter writer, string line, Exception failure)
    {
        try
        {
            var json = JsonRpcEnvelope.ReadObject(line, out _);
            if (json == null || !JsonRpcEnvelope.TryReadRequest(json, out var request) || request.IsNotification)
                return;
            var body = JsonRpcResponses.Error(request.Id, JsonRpcResponses.InternalError, InternalErrorMessage(failure));
            await writer.WriteLineAsync(JsonSerializer.Serialize(body, Json.WireOptions));
            await writer.FlushAsync();
        }
        catch (Exception ex)
        {
            // stdout is gone or the id is unreadable; there is nowhere left to answer.
            _log.Error($"Could not report the failure to the client: {LogText.Redact(ex.ToString())}");
        }
    }

    /// <summary>The one spelling of an unhandled failure on the wire: the type, its message, no stack.</summary>
    internal static string InternalErrorMessage(Exception failure) =>
        $"Internal error: {failure.GetType().Name}: {failure.Message}";
}
