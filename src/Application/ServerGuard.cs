using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Keeps one server of a corpus for each process that starts servers, which is one MCP client session, and ends a server
/// whose client is gone. A server that opens a corpus writes its record in the corpus's folder (<see cref="ServerRecords"/>)
/// and reads the others there. A record of a process that has ended is removed. Another server started by the same process
/// (the same id and the same start) that lists the same files of the folder is one that client no longer uses, so of the two
/// the older stops: this server leaves it a stop request, or, when this server is the older, stops itself. One set to list
/// other files answers from other documents, so the client uses both, and both stay. A server still running
/// <see cref="StopPatience"/> after it was asked is ended, and only once the system confirms it is a doclens process started by
/// that same process; a server another process started stays. While it serves, a server looks every
/// <see cref="WatchInterval"/> for a stop request left for it and for whether the process that started it still runs, and on
/// either it stops: it answers the call in progress and shuts down as at the end of its input. Every wait is on the one
/// clock; nothing outside the corpus's folder is read or written. With DOCLENS_ONE_SERVER_PER_CLIENT off, for a host that
/// runs several sessions from one process, a server never asks another to stop and never stops itself for a newer one: it still
/// writes its record, removes the records of processes that have ended, and watches for its parent and for a stop request.
/// </summary>
internal sealed class ServerGuard : IDisposable
{
    /// <summary>How often a serving server looks for a stop request and for the process that started it.</summary>
    public static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long a server asked to stop has to exit before it is ended: to see the request, answer a call and close.</summary>
    public static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(30);

    /// <summary>How often the server that asked looks whether the other has exited.</summary>
    public static readonly TimeSpan ExitPoll = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a server that was ended has to be gone before its record is left to the next server of the corpus.</summary>
    public static readonly TimeSpan EndGrace = TimeSpan.FromSeconds(5);

    private readonly IProcessTable _processes;
    private readonly TimeProvider _time;
    private readonly string _build;
    private readonly bool _oneServerPerClient;
    private readonly ILog _log;
    private readonly object _gate = new();

    /// <summary>Cancelled when the server closes, which ends the watch and every wait for another server to exit.</summary>
    private readonly CancellationTokenSource _closing = new();

    /// <summary>Cancelled when this server should shut down.</summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>The folder this server's record is in, or null while it has none.</summary>
    private string? _folder;

    /// <summary>The servers this one has asked to stop.</summary>
    private readonly HashSet<ProcessStamp> _asked = new();

    private bool _watching;
    private bool _stopped;

    public ServerGuard(IProcessTable processes, TimeProvider time, DocLensConfig config, ILog log)
    {
        _processes = processes;
        _time = time;
        _build = config.Build;
        _oneServerPerClient = config.OneServerPerClient;
        _log = log;
    }

    /// <summary>Cancelled once this server should shut down: asked to by a newer server of its corpus, or its client gone.</summary>
    public CancellationToken Stopping => _stopping.Token;

    /// <summary>
    /// Records this server in <paramref name="folder"/>, the folder of the corpus it has just opened, in place of the record
    /// it kept for the corpus it had open before, and settles which server of the corpus each client keeps, among those that
    /// list the same files (<paramref name="listing"/>). A folder that cannot be written leaves the server without a record,
    /// saying so; the corpus stays open.
    /// </summary>
    public void Claim(string folder, string listing)
    {
        var self = _processes.Self;
        string? before;
        lock (_gate)
            (before, _folder) = (_folder, folder);
        try
        {
            if (before != null && before != folder)
                Forget(before, self);
            if (ServerRecords.ReadStop(folder, self.Pid) is { } stale && stale.Server != self)
                ServerRecords.DeleteStop(folder, self.Pid);
            ServerRecords.WriteRecord(folder, new ServerRecord(self, _processes.Parent ?? default, _build, listing));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"server: {CorpusLocation.Slashes(folder)} could not keep this server's record ({ex.GetType().Name}: "
                + $"{LogText.Clip(ex.Message)}), so another server of the corpus for the same client is not stopped");
            return;
        }
        foreach (var pid in ServerRecords.Pids(folder, ServerRecords.RecordExtension).Where(pid => pid != self.Pid))
        {
            try
            {
                Meet(folder, pid, self, listing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn($"server: the record of doclens {pid} in {CorpusLocation.Slashes(folder)} could not be settled "
                    + $"({ex.GetType().Name}: {LogText.Clip(ex.Message)})");
            }
        }
        foreach (var pid in ServerRecords.Pids(folder, ServerRecords.StopExtension).Where(pid => pid != self.Pid))
        {
            // A request left for a process that has ended asks nothing of anyone.
            if (ServerRecords.ReadStop(folder, pid) is { } request && !_processes.IsRunning(request.Server))
                TryDeleteStop(folder, pid);
        }
    }

    /// <summary>Removes this server's record from the folder it is in, and any stop request left for it.</summary>
    public void Release()
    {
        string? folder;
        lock (_gate)
            (folder, _folder) = (_folder, null);
        if (folder == null)
            return;
        try
        {
            Forget(folder, _processes.Self);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"server: this server's record in {CorpusLocation.Slashes(folder)} could not be removed ({ex.GetType().Name}: "
                + $"{LogText.Clip(ex.Message)}); the next server that opens the corpus removes it");
        }
    }

    /// <summary>Starts looking, every <see cref="WatchInterval"/> until the server closes, for a reason to stop; once is enough.</summary>
    public void Watch()
    {
        lock (_gate)
        {
            if (_watching)
                return;
            _watching = true;
        }
        _ = Task.Run(() => WatchAsync(_closing.Token), CancellationToken.None);
    }

    /// <summary>Ends the watch and every wait for another server to exit, and removes this server's record.</summary>
    public void Dispose()
    {
        _closing.Cancel();
        Release();
    }

    /// <summary>
    /// What this server, which lists the files <paramref name="listing"/> says, does about the record of
    /// <paramref name="pid"/> in its corpus's folder.
    /// </summary>
    private void Meet(string folder, int pid, ProcessStamp self, string listing)
    {
        if (ServerRecords.ReadRecord(folder, pid) is not { } other)
            return;
        if (!_processes.IsRunning(other.Server))
        {
            Forget(folder, other.Server);
            _log.Info($"server: the record of doclens {pid}, which has ended, is removed");
            return;
        }
        if (!_oneServerPerClient || _processes.Parent is not { } parent || other.Parent != parent || other.Listing != listing)
            return;
        if (Older(self, other.Server))
        {
            Stop($"doclens {pid}, started after this server by the same client, serves this corpus");
            return;
        }
        lock (_gate)
        {
            // A reload of the corpus meets it again while the first request is still being seen out.
            if (!_asked.Add(other.Server))
                return;
        }
        ServerRecords.WriteStop(folder, new StopRequest(other.Server, self.Pid));
        _log.Info($"server: doclens {pid} ({LogText.Clip(other.Build)}) serves this corpus for the same client and is asked to stop");
        _ = Task.Run(() => SeeOutAsync(folder, other.Server, parent), CancellationToken.None);
    }

    /// <summary>Whether <paramref name="one"/> started before <paramref name="other"/>; at one tick, the lower id is the older.</summary>
    private static bool Older(ProcessStamp one, ProcessStamp other) =>
        one.Started < other.Started || (one.Started == other.Started && one.Pid < other.Pid);

    /// <summary>
    /// Waits for <paramref name="older"/>, asked to stop, to exit; ends it once <see cref="StopPatience"/> has passed, when the
    /// system confirms it is a doclens process <paramref name="parent"/> started, and removes its record once it is gone.
    /// </summary>
    private async Task SeeOutAsync(string folder, ProcessStamp older, ProcessStamp parent)
    {
        try
        {
            var asked = _time.GetTimestamp();
            var ended = false;
            while (_processes.IsRunning(older))
            {
                var waited = _time.GetElapsedTime(asked);
                if (waited >= StopPatience + EndGrace)
                    return;
                if (waited >= StopPatience && !ended)
                {
                    ended = _processes.TryEnd(older, parent);
                    var late = $"server: doclens {older.Pid} did not stop within {StopPatience.TotalSeconds:0}s of being asked";
                    _log.Warn(ended
                        ? $"{late} and was ended"
                        : $"{late} and is left running, since the system does not confirm it is a doclens server started by the same client");
                    if (!ended)
                        return;
                }
                await Task.Delay(ExitPoll, _time, _closing.Token);
            }
            Forget(folder, older);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            // This server closes first; the next server that opens the corpus settles the other.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"server: the record of doclens {older.Pid} could not be removed ({ex.GetType().Name}: {LogText.Clip(ex.Message)})");
        }
    }

    /// <summary>
    /// Every <see cref="WatchInterval"/>: stops this server once the process that started it has ended, or once a stop request
    /// left beside its record names it.
    /// </summary>
    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                await Task.Delay(WatchInterval, _time, cancellationToken);
                string? folder;
                lock (_gate)
                    folder = _folder;
                if (_processes.Parent is { } parent && !_processes.IsRunning(parent))
                    Stop($"the process that started this server, {parent.Pid}, has ended");
                else if (folder != null && ServerRecords.ReadStop(folder, _processes.Self.Pid) is { } request
                         && request.Server == _processes.Self)
                    Stop($"doclens {request.By}, a newer server of this corpus for the same client, asked this one to stop");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The server has closed.
        }
    }

    /// <summary>Says why this server stops and cancels <see cref="Stopping"/>, once.</summary>
    private void Stop(string reason)
    {
        lock (_gate)
        {
            if (_stopped)
                return;
            _stopped = true;
        }
        _log.Info($"server: {reason}; this server shuts down once the call in progress is answered");
        _stopping.Cancel();
    }

    /// <summary>Removes the record of <paramref name="server"/> from <paramref name="folder"/>, and a stop request left for it.</summary>
    private static void Forget(string folder, ProcessStamp server)
    {
        ServerRecords.DeleteRecord(folder, server);
        if (ServerRecords.ReadStop(folder, server.Pid) is { } request && request.Server == server)
            ServerRecords.DeleteStop(folder, server.Pid);
    }

    /// <summary>Deletes a stop request; one another process holds open stays for the next server that opens the corpus.</summary>
    private static void TryDeleteStop(string folder, int pid)
    {
        try
        {
            ServerRecords.DeleteStop(folder, pid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next server that opens the corpus.
        }
    }
}
