using System.Globalization;
using System.Text.Json;

namespace DocLensMcp.Storage;

/// <summary>
/// A process as the operating system tells it apart while it runs: its id and its start, so a process given the id of one
/// that ended is another process. The start is a number only compared on the machine that read it: on Windows and macOS
/// the start time in UTC ticks, on Linux the clock ticks from boot to the start.
/// </summary>
internal readonly record struct ProcessStamp(int Pid, long Started);

/// <summary>
/// What a running server writes about itself in the folder of the corpus it has open: itself, the process that started it
/// (a pid of 0 when the system did not say), its build, and a tag of the settings that say which files of the folder are its
/// documents.
/// </summary>
internal sealed record ServerRecord(ProcessStamp Server, ProcessStamp Parent, string Build, string Listing);

/// <summary>A request that the server <see cref="Server"/> stop, left beside its record by the server of pid <see cref="By"/>.</summary>
internal sealed record StopRequest(ProcessStamp Server, int By);

/// <summary>
/// The files running servers keep in the folder of the corpus they have open, beside its index: each server's record,
/// <c>server-&lt;pid&gt;.json</c>, and a stop request another server leaves for it, <c>server-&lt;pid&gt;.stop</c>. Each is a
/// small JSON object written whole under a temporary name and moved into place, so a reader never sees half of one, and
/// read only up to <see cref="MaxBytes"/>, so a file that is not one reads as nothing. Every path is in the folder given;
/// nothing outside it is listed, read or written.
/// </summary>
internal static class ServerRecords
{
    /// <summary>What the name of every record and stop request begins with, before the server's pid.</summary>
    public const string Prefix = "server-";

    public const string RecordExtension = ".json";

    public const string StopExtension = ".stop";

    /// <summary>The most bytes a record or a stop request is read to; both are far smaller.</summary>
    public const int MaxBytes = 4096;

    /// <summary>The longest build or tag a record is read with; a build identity is a version and a module id.</summary>
    public const int MaxTextLength = 200;

    public static string RecordFile(string folder, int pid) => Path.Combine(folder, Name(pid, RecordExtension));

    public static string StopFile(string folder, int pid) => Path.Combine(folder, Name(pid, StopExtension));

    /// <summary>
    /// The pids of the files in <paramref name="folder"/> named as records, or as stop requests, by
    /// <paramref name="extension"/>: <c>server-</c>, a pid as the system writes one, and the extension. A folder that cannot
    /// be listed has none.
    /// </summary>
    public static IReadOnlyList<int> Pids(string folder, string extension)
    {
        var pids = new List<int>();
        try
        {
            if (!Directory.Exists(folder))
                return pids;
            foreach (var file in Directory.EnumerateFiles(folder, Prefix + "*" + extension))
            {
                var name = Path.GetFileName(file);
                if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(extension, StringComparison.Ordinal))
                    continue;
                if (int.TryParse(name[Prefix.Length..^extension.Length], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                    && pid > 0 && Name(pid, extension) == name)
                    pids.Add(pid);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The pids listed before the failure are still the folder's.
        }
        return pids;
    }

    /// <summary>Writes a server's record, replacing the one it wrote before.</summary>
    public static void WriteRecord(string folder, ServerRecord record) =>
        Replace(RecordFile(folder, record.Server.Pid), writer =>
        {
            Write(writer, record.Server);
            writer.WriteNumber("parentPid", record.Parent.Pid);
            writer.WriteNumber("parentStarted", record.Parent.Started);
            writer.WriteString("build", record.Build);
            writer.WriteString("listing", record.Listing);
        });

    /// <summary>The record of <paramref name="pid"/>, or null when there is none or it cannot be read as one of that pid.</summary>
    public static ServerRecord? ReadRecord(string folder, int pid)
    {
        if (Read(RecordFile(folder, pid)) is not { } json || Stamp(json, "pid", "started") is not { } server || server.Pid != pid
            || Stamp(json, "parentPid", "parentStarted") is not { } parent
            || Text(json, "build") is not { } build || Text(json, "listing") is not { } listing)
            return null;
        return new ServerRecord(server, parent, build, listing);
    }

    /// <summary>Leaves a stop request beside the record of the server it names.</summary>
    public static void WriteStop(string folder, StopRequest request) =>
        Replace(StopFile(folder, request.Server.Pid), writer =>
        {
            Write(writer, request.Server);
            writer.WriteNumber("by", request.By);
        });

    /// <summary>The stop request left for <paramref name="pid"/>, or null when there is none or it cannot be read as one for it.</summary>
    public static StopRequest? ReadStop(string folder, int pid)
    {
        if (Read(StopFile(folder, pid)) is not { } json || Stamp(json, "pid", "started") is not { } server || server.Pid != pid
            || !json.TryGetProperty("by", out var by) || !by.TryGetInt32(out var requester))
            return null;
        return new StopRequest(server, requester);
    }

    /// <summary>Deletes the record of <paramref name="server"/> when the record names it, not another process of its pid.</summary>
    public static void DeleteRecord(string folder, ProcessStamp server)
    {
        if (ReadRecord(folder, server.Pid)?.Server == server)
            File.Delete(RecordFile(folder, server.Pid));
    }

    /// <summary>Deletes the stop request left for <paramref name="pid"/>, whoever it names.</summary>
    public static void DeleteStop(string folder, int pid) => File.Delete(StopFile(folder, pid));

    private static string Name(int pid, string extension) => Prefix + pid.ToString(CultureInfo.InvariantCulture) + extension;

    private static void Write(Utf8JsonWriter writer, ProcessStamp server)
    {
        writer.WriteNumber("pid", server.Pid);
        writer.WriteNumber("started", server.Started);
    }

    /// <summary>
    /// Writes the object under a name of the writing process's own and moves it into place over the one before, so a
    /// reader finds the old file or the new one, whole.
    /// </summary>
    private static void Replace(string path, Action<Utf8JsonWriter> members)
    {
        var temporary = $"{path}.{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                members(writer);
                writer.WriteEndObject();
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>
    /// A file's JSON object, read through a handle that lets its writer replace it and others delete it; null when the file
    /// is missing, unreadable, larger than <see cref="MaxBytes"/> or no JSON object.
    /// </summary>
    private static JsonElement? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[MaxBytes + 1];
            var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (read > MaxBytes)
                return null;
            using var document = JsonDocument.Parse(bytes.AsMemory(0, read));
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>A text member, cut to <see cref="MaxTextLength"/>, or null when there is none.</summary>
    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var member) && member.ValueKind == JsonValueKind.String && member.GetString() is { } text
            ? text[..Math.Min(text.Length, MaxTextLength)]
            : null;

    private static ProcessStamp? Stamp(JsonElement json, string pid, string started) =>
        json.TryGetProperty(pid, out var id) && id.TryGetInt32(out var number)
        && json.TryGetProperty(started, out var start) && start.TryGetInt64(out var ticks)
            ? new ProcessStamp(number, ticks)
            : null;
}
