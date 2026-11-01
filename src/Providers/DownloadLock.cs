namespace DocLensMcp.Providers;

/// <summary>
/// The lock file beside a model file being downloaded, held alone for as long as the download runs, so two doclens
/// processes never write one partial file: on Windows the sharing mode refuses a second holder, and on Linux and
/// macOS .NET's advisory lock per open does. The file is deleted when its holder closes it.
/// </summary>
internal sealed class DownloadLock : IDisposable
{
    public const string Suffix = ".lock";

    private readonly FileStream _held;

    private DownloadLock(FileStream held)
    {
        _held = held;
    }

    /// <summary>The lock beside <paramref name="modelFile"/>, or null when another process holds it.</summary>
    public static DownloadLock? TryTake(string modelFile)
    {
        try
        {
            return new(new FileStream(modelFile + Suffix, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.DeleteOnClose));
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a process holds the lock beside <paramref name="modelFile"/>: its file exists and cannot be opened
    /// alone. Nothing is created to find out.
    /// </summary>
    public static bool IsHeld(string modelFile)
    {
        var path = modelFile + Suffix;
        if (!File.Exists(path))
            return false;
        try
        {
            using var alone = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose() => _held.Dispose();

    /// <summary>
    /// Whether an open failed because another process holds the file: on Windows a sharing or lock violation, and on
    /// Linux and macOS the EWOULDBLOCK .NET raises, its errno as the HResult, when another holder's lock refuses this one.
    /// </summary>
    private static bool IsSharingViolation(IOException ex) =>
        OperatingSystem.IsWindows()
            ? ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
            : ex.HResult == (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() ? 11 : 35);
}
