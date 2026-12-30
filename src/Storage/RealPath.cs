using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DocLensMcp.Storage;

/// <summary>
/// The one path a file or folder has, however it was written: links, short names, a substituted drive and, where the file
/// system does not tell cases apart, the case of each name are resolved by the operating system itself
/// (GetFinalPathNameByHandle on Windows, realpath elsewhere).
/// </summary>
internal static class RealPath
{
    private const int OpenExisting = 3;

    /// <summary>What CreateFile needs to open a directory.</summary>
    private const int BackupSemantics = 0x02000000;

    private const string Extended = @"\\?\", ExtendedShare = @"\\?\UNC\";

    /// <summary>Longer than PATH_MAX and its NUL on every Unix: 4,096 on Linux, 1,024 on macOS.</summary>
    private const int UnixBuffer = 4097;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, int access, FileShare share, IntPtr security, int disposition, int flags,
        IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern int GetFinalPathName(SafeFileHandle file, [Out] char[] path, int length, int flags);

    [DllImport("libc", EntryPoint = "realpath")]
    private static extern IntPtr UnixRealPath(byte[] path, byte[] resolved);

    /// <summary>
    /// The real path of <paramref name="path"/>, without a trailing separator. What does not exist yet is put, as written,
    /// under its nearest ancestor that does; a path the system resolves nothing of is the full path as written.
    /// </summary>
    public static string Of(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var (current, rest) = (full, "");
        while (true)
        {
            if (Resolve(current) is { } real)
                return Path.TrimEndingDirectorySeparator(Path.Combine(real, rest));
            if (Path.GetDirectoryName(current) is not { Length: > 0 } parent)
                return full;
            (current, rest) = (parent, Path.Combine(Path.GetFileName(current), rest));
        }
    }

    /// <summary>What the system resolves <paramref name="path"/> to, or null when nothing is there or it does not say.</summary>
    private static string? Resolve(string path)
    {
        if (OperatingSystem.IsWindows())
            return OnWindows(path);
        var resolved = new byte[UnixBuffer];
        return UnixRealPath(Encoding.UTF8.GetBytes(path + "\0"), resolved) == IntPtr.Zero
            ? null
            : Encoding.UTF8.GetString(resolved, 0, Array.IndexOf(resolved, (byte)0));
    }

    private static string? OnWindows(string path)
    {
        var name = path.StartsWith(Extended, StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? ExtendedShare + path[2..]
            : Extended + path;
        // Opened for nothing but its name, which asks for no right to read it.
        using var file = CreateFile(name, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (file.IsInvalid)
            return null;
        var buffer = new char[512];
        var length = GetFinalPathName(file, buffer, buffer.Length, 0);
        if (length > buffer.Length)
        {
            buffer = new char[length];
            length = GetFinalPathName(file, buffer, buffer.Length, 0);
        }
        if (length <= 0 || length > buffer.Length)
            return null;
        var real = new string(buffer, 0, length);
        return real.StartsWith(ExtendedShare, StringComparison.Ordinal) ? @"\\" + real[ExtendedShare.Length..]
            : real.StartsWith(Extended, StringComparison.Ordinal) ? real[Extended.Length..]
            : real;
    }
}
