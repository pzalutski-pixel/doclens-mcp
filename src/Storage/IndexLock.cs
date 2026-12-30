namespace DocLensMcp.Storage;

/// <summary>
/// The lock file beside an open index, its name plus <see cref="Suffix"/>, which every server with the index open holds
/// shared. The sweep deletes an index only when it can take the lock alone: on Windows the sharing mode refuses it, and on
/// Linux and macOS .NET's advisory lock per open does. A second lock, its name plus <see cref="AnewSuffix"/>, is held alone by
/// the one server building a damaged index again.
/// </summary>
internal sealed class IndexLock : IDisposable
{
    public const string Suffix = ".lock";

    public const string AnewSuffix = ".anew";

    /// <summary>How long opening an index waits for a server that holds one of its locks alone.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FileStream _held;
    private readonly string _path;

    private IndexLock(string path, FileShare share)
    {
        _path = path;
        _held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, share);
    }

    /// <summary>
    /// Holds the lock beside <paramref name="indexFile"/>, shared with any other server, once no sweep holds it alone to
    /// decide whether to delete the index.
    /// </summary>
    public static IndexLock Keep(string indexFile, TimeProvider time, CancellationToken cancellationToken) =>
        Wait(indexFile + Suffix, FileShare.ReadWrite, time, cancellationToken);

    /// <summary>Holds, alone, the lock on building <paramref name="indexFile"/> again, once no other server holds it.</summary>
    public static IndexLock KeepAnew(string indexFile, TimeProvider time, CancellationToken cancellationToken) =>
        Wait(indexFile + AnewSuffix, FileShare.None, time, cancellationToken);

    /// <summary>
    /// Opens a lock, retrying with growing delays on the given clock for <see cref="Patience"/> while another process holds
    /// it, then naming it; any other failure, such as a full disk, is raised at once.
    /// </summary>
    private static IndexLock Wait(string path, FileShare share, TimeProvider time, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        for (var delay = 1; ; delay = Math.Min(delay * 2, 100))
        {
            try
            {
                return new(path, share);
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                if (time.GetElapsedTime(started) >= Patience)
                    throw new IndexLockHeldException(path, ex);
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

/// <summary>Another doclens process held a lock of an index for as long as an open waits; the load reports it, naming the lock.</summary>
internal sealed class IndexLockHeldException : IOException
{
    public IndexLockHeldException(string lockFile, Exception inner)
        : base($"the lock {lockFile} is held by another doclens process, sweeping the corpus's data folder or building the index again", inner)
    {
        LockFile = lockFile;
    }

    /// <summary>The lock file another process holds.</summary>
    public string LockFile { get; }
}
