using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DocLensMcp.Application;

/// <summary>
/// What .NET's <see cref="System.Diagnostics.Process"/> reads about another process but does not make public: the id of the
/// process that started it and the command line it was started with, asked of Windows and of macOS. Linux says both in
/// /proc, which <see cref="ProcessTable"/> reads itself. A call that fails answers null.
/// </summary>
internal static class NativeProcesses
{
    private const int ProcessBasicInformation = 0;

    private const int ProcessCommandLineInformation = 60;

    /// <summary>PROCESS_BASIC_INFORMATION: six pointer-sized members, the parent's id the last.</summary>
    private static readonly int _basicInformationSize = 6 * IntPtr.Size;

    /// <summary>The longest Windows command line, 32,767 UTF-16 characters, after the UNICODE_STRING that describes it.</summary>
    private const int CommandLineBytes = 32767 * 2 + 16;

    private const int ProcPidTbsdInfo = 3;

    /// <summary>The size of macOS's proc_bsdinfo, and where the parent's id lies in it: after flags, status, exit status and pid.</summary>
    private const int BsdInfoSize = 136;

    private const int BsdInfoParentOffset = 16;

    private const int CtlKern = 1;

    private const int KernProcArgs2 = 49;

    /// <summary>The most bytes of arguments and environment read for one process, and the most arguments taken from them.</summary>
    private const int MaxArgumentBytes = 4 << 20;

    private const int MaxArguments = 4096;

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int informationClass, IntPtr information, int length,
        out int returned);

    [DllImport("libproc", EntryPoint = "proc_pidinfo")]
    private static extern int ProcPidInfo(int pid, int flavor, ulong argument, byte[] buffer, int size);

    [DllImport("libc", EntryPoint = "sysctl")]
    private static extern int Sysctl(int[] name, uint length, byte[]? old, ref nuint oldLength, IntPtr replacement,
        nuint replacementLength);

    /// <summary>On Windows, the id of the process that started the one <paramref name="process"/> is a handle to.</summary>
    public static int? WindowsParent(SafeProcessHandle process)
    {
        var buffer = Marshal.AllocHGlobal(_basicInformationSize);
        try
        {
            return NtQueryInformationProcess(process, ProcessBasicInformation, buffer, _basicInformationSize, out _) == 0
                ? (int)Marshal.ReadIntPtr(buffer, 5 * IntPtr.Size)
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>On Windows, the command line the process <paramref name="process"/> is a handle to was started with.</summary>
    public static string? WindowsCommandLine(SafeProcessHandle process)
    {
        var buffer = Marshal.AllocHGlobal(CommandLineBytes);
        try
        {
            if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, CommandLineBytes, out _) != 0)
                return null;
            // A UNICODE_STRING: its length in bytes, then, at the next pointer boundary, where its characters are, in this buffer.
            var length = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>On macOS, the id of the process that started <paramref name="pid"/>.</summary>
    public static int? MacParent(int pid)
    {
        var info = new byte[BsdInfoSize];
        return ProcPidInfo(pid, ProcPidTbsdInfo, 0, info, info.Length) == info.Length
            ? BitConverter.ToInt32(info, BsdInfoParentOffset)
            : null;
    }

    /// <summary>
    /// On macOS, the arguments <paramref name="pid"/> was started with, the program first. KERN_PROCARGS2 gives the count of
    /// arguments, the executable's path, padding NULs, then the arguments, each ending in a NUL, then the environment.
    /// </summary>
    public static IReadOnlyList<string>? MacArguments(int pid)
    {
        int[] name = { CtlKern, KernProcArgs2, pid };
        nuint size = 0;
        if (Sysctl(name, (uint)name.Length, null, ref size, IntPtr.Zero, 0) != 0 || size < sizeof(int) || size > MaxArgumentBytes)
            return null;
        var buffer = new byte[(int)size];
        if (Sysctl(name, (uint)name.Length, buffer, ref size, IntPtr.Zero, 0) != 0 || size < sizeof(int) || size > (nuint)buffer.Length)
            return null;
        var end = (int)size;
        var count = Math.Min(BitConverter.ToInt32(buffer, 0), MaxArguments);
        var at = Array.IndexOf(buffer, (byte)0, sizeof(int), end - sizeof(int));
        while (at >= 0 && at < end && buffer[at] == 0)
            at++;
        var arguments = new List<string>();
        while (at >= 0 && at < end && arguments.Count < count)
        {
            var stop = Array.IndexOf(buffer, (byte)0, at, end - at);
            var length = (stop < 0 ? end : stop) - at;
            arguments.Add(Encoding.UTF8.GetString(buffer, at, length));
            at += length + 1;
        }
        return arguments;
    }
}
