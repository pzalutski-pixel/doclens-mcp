namespace DocLensMcp.Storage;

/// <summary>
/// The lock file beside an open index, its name plus <see cref="Suffix"/>, which every server with the index open holds
/// shared. The sweep deletes an index only when it can take the lock alone: on Windows the sharing mode refuses it, and on
/// Linux and macOS .NET's advisory lock per open does.
/// </summary>
internal sealed class IndexLock : IDisposable
{
    public const string Suffix = ".lock";

    /// <summary>How long opening an index waits for a sweep that holds its lock alone.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FileStream _held;
    private readonly string _path;

    private IndexLock(string path, FileShare share)
    {
        _path = path;
        _held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, share);
    }

    /// <summary>
    /// Holds the lock beside <paramref name="indexFile"/>, shared with any other server. A sweep holding it alone is briefly
    /// deciding whether to delete the index, so the open retries with growing delays on the given clock for
    /// <see cref="Patience"/>, then names the lock; any other failure, such as a full disk, is raised at once.
    /// </summary>
    public static IndexLock Keep(string indexFile, TimeProvider time, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        for (var delay = 1; ; delay = Math.Min(delay * 2, 100))
        {
            try
            {
                return new(indexFile + Suffix, FileShare.ReadWrite);
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                if (time.GetElapsedTime(started) >= Patience)
                    throw new IndexLockHeldException(indexFile + Suffix, ex);
                // A timer on the injected clock, so the wait follows that clock.
                Task.Delay(TimeSpan.FromMilliseconds(delay), time, cancellationToken).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>
    /// Whether an open failed because another process holds the file: on
    /// Windows a sharing or lock violation (ERROR_SHARING_VIOLATION,
    /// ERROR_LOCK_VIOLATION), and on Linux and macOS the EWOULDBLOCK .NET
    /// raises, its errno as the HResult, when another holder's advisory lock
    /// refuses this one.
    /// </summary>
    private static bool IsSharingViolation(IOException ex) =>
        OperatingSystem.IsWindows()
            ? ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
            : ex.HResult == (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() ? 11 : 35);

    /// <summary>The lock beside <paramref name="indexFile"/> taken alone, or null when a server holds it.</summary>
    public static IndexLock? TakeAlone(string indexFile)
    {
        try
        {
            return new IndexLock(indexFile + Suffix, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Releases a lock taken alone and deletes its file: while still held where the system allows it (Linux and macOS, so
    /// no server can come to hold the file being deleted), and otherwise once released, unless a server has opened it
    /// since, because Windows deletes no file another process has open.
    /// </summary>
    public void ReleaseAndDelete()
    {
        var deleted = TryDelete();
        _held.Dispose();
        if (!deleted)
            TryDelete();
    }

    public void Dispose() => _held.Dispose();

    private bool TryDelete()
    {
        try
        {
            File.Delete(_path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Another doclens process's sweep held an index's lock alone for as long as an open waits; the load reports it, naming the lock.</summary>
internal sealed class IndexLockHeldException : IOException
{
    public IndexLockHeldException(string lockFile, Exception inner)
        : base($"the lock {lockFile} is held by another doclens process sweeping the corpus's data folder", inner)
    {
        LockFile = lockFile;
    }

    /// <summary>The lock file that could not be shared.</summary>
    public string LockFile { get; }
}
