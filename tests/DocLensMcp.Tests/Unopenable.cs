using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DocLensMcp.Tests;

/// <summary>
/// Makes files that no open can reach while their directory entries stay listed. On Windows each
/// file is held open and marked for deletion, which fails every later open, even one asking for no
/// access, where a no-sharing lock refuses only opens that ask for access. Elsewhere each file's
/// mode is set to none, refusing every open by a non-root user. Disposing deletes the files on
/// Windows and restores their modes elsewhere.
/// </summary>
internal sealed class Unopenable : IDisposable
{
    private readonly List<SafeFileHandle> _handles = new();
    private readonly List<(string Path, UnixFileMode Mode)> _modes = new();

    private Unopenable()
    {
    }

    public static Unopenable Make(IEnumerable<string> files)
    {
        var made = new Unopenable();
        foreach (var file in files)
        {
            if (OperatingSystem.IsWindows())
            {
                var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    FileOptions.DeleteOnClose);
                made._handles.Add(handle);
                var disposition = new FileDispositionInfo { DeleteFile = 1 };
                if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, sizeof(byte)))
                    throw new IOException($"could not mark {file} for deletion: error {Marshal.GetLastWin32Error()}");
            }
            else
            {
                made._modes.Add((file, File.GetUnixFileMode(file)));
                File.SetUnixFileMode(file, UnixFileMode.None);
            }
        }
        return made;
    }

    /// <summary>Whether an open of the file that asks for no access at all is refused, as it must be for the probe to prove anything.</summary>
    public static bool RefusesEveryOpen(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.OpenRead(file).Dispose();
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
        using var handle = CreateFileW(file, 0, 7, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        return handle.IsInvalid;
    }

    public void Dispose()
    {
        _handles.ForEach(h => h.Dispose());
        if (OperatingSystem.IsWindows())
            return;
        foreach (var (path, mode) in _modes)
            File.SetUnixFileMode(path, mode);
    }

    private const int FileDispositionInfoClass = 4;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;

    private struct FileDispositionInfo
    {
        public byte DeleteFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref FileDispositionInfo info, int size);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition,
        uint flags, IntPtr template);
}
