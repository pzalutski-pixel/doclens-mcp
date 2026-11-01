using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// The processes of this machine, read from the operating system through .NET's <see cref="Process"/> where it says enough,
/// and through the system itself where it does not. What each system gives:
/// <list type="bullet">
/// <item>Windows: the start is the creation time (<see cref="Process.StartTime"/>), exact to 100 ns. The parent's id is
/// PROCESS_BASIC_INFORMATION's InheritedFromUniqueProcessId, which stays after the parent ends and may then belong to a later
/// process, so a parent that started after this process is no parent. The command line is ProcessCommandLineInformation.</item>
/// <item>Linux: /proc/&lt;pid&gt;/stat gives the state (Z for a process that ended and is not yet reaped), the parent's id and
/// the start in clock ticks from boot, which every process reads alike; <see cref="Process.StartTime"/> adds a boot time each
/// process works out from its own reading of the clock, so two processes can differ on it. The command line is
/// /proc/&lt;pid&gt;/cmdline. A process whose parent ends is given another parent, so the parent is read once, at start.</item>
/// <item>macOS: proc_pidinfo's proc_bsdinfo gives the parent's id, and the start (<see cref="Process.StartTime"/>) comes from
/// the same record, to the microsecond. The command line is sysctl's KERN_PROCARGS2.</item>
/// </list>
/// Any other system gives the start through <see cref="Process.StartTime"/> and no parent or command line, so nothing is
/// ended there.
/// </summary>
internal sealed class ProcessTable : IProcessTable
{
    /// <summary>What a doclens process runs: the self-contained binary or the .NET tool's command, or the dll under dotnet.</summary>
    private static readonly string[] _doclens = { "doclens", "doclens.exe", "doclens.dll" };

    /// <summary>The most bytes of a stat line read; one is a few hundred.</summary>
    private const int MaxStatBytes = 4096;

    /// <summary>The most bytes of a command line read; one that names doclens names it among its first arguments.</summary>
    private const int MaxCommandLineBytes = 65536;

    public ProcessTable()
    {
        Self = StampOf(Environment.ProcessId) ?? new ProcessStamp(Environment.ProcessId, 0);
        Parent = ParentPid(Self.Pid) is { } pid && pid > 0 && StampOf(pid) is { } parent && parent.Started <= Self.Started
            ? parent
            : null;
    }

    public ProcessStamp Self { get; }

    public ProcessStamp? Parent { get; }

    public bool IsRunning(ProcessStamp process) => Look(process.Pid, out var known) is { } running ? running == process : !known;

    /// <summary>The process running under <paramref name="pid"/>, or null when none runs or the system does not say.</summary>
    public static ProcessStamp? StampOf(int pid) => Look(pid, out _);

    /// <summary>
    /// The process running under <paramref name="pid"/>, or null when none runs, which the system says by having no
    /// process of the id, or one that has ended; <paramref name="known"/> is false when it does not say either way.
    /// </summary>
    private static ProcessStamp? Look(int pid, out bool known)
    {
        known = true;
        if (OperatingSystem.IsLinux())
        {
            if (LinuxStat(pid, out var gone) is { } stat)
                return stat.State is 'Z' or 'X' or 'x' ? null : new ProcessStamp(pid, stat.Started);
            known = gone;
            return null;
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited ? null : new ProcessStamp(pid, process.StartTime.ToUniversalTime().Ticks);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // No process has the id, or the one that had it has just ended.
            return null;
        }
        catch (Exception ex) when (Unreadable(ex))
        {
            known = false;
            return null;
        }
    }

    public bool TryEnd(ProcessStamp process, ProcessStamp parent)
    {
        try
        {
            using var running = Process.GetProcessById(process.Pid);
            // On Windows the handle held from here to the kill keeps the id from passing to another process meanwhile.
            if (OperatingSystem.IsWindows())
                _ = running.SafeHandle;
            // Each is confirmed by what the system says; a process it says nothing about is left alone.
            if (StampOf(process.Pid) != process || StampOf(parent.Pid) != parent || ParentPid(process.Pid) != parent.Pid
                || !NamesDocLens(Arguments(process.Pid)))
                return false;
            running.Kill();
            return true;
        }
        catch (Exception ex) when (Unreadable(ex))
        {
            return false;
        }
    }

    /// <summary>The id of the process that started <paramref name="pid"/>, or null when the system does not say.</summary>
    private static int? ParentPid(int pid)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return LinuxStat(pid, out _)?.Parent;
            if (OperatingSystem.IsMacOS())
                return NativeProcesses.MacParent(pid);
            if (!OperatingSystem.IsWindows())
                return null;
            using var process = Process.GetProcessById(pid);
            return NativeProcesses.WindowsParent(process.SafeHandle);
        }
        catch (Exception ex) when (Unreadable(ex))
        {
            return null;
        }
    }

    /// <summary>The arguments <paramref name="pid"/> was started with, the program first, or null when the system does not say.</summary>
    private static IReadOnlyList<string>? Arguments(int pid)
    {
        if (OperatingSystem.IsLinux())
            return ReadProc(pid, "cmdline", MaxCommandLineBytes, out _)?.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (OperatingSystem.IsMacOS())
            return NativeProcesses.MacArguments(pid);
        if (!OperatingSystem.IsWindows())
            return null;
        using var process = Process.GetProcessById(pid);
        return NativeProcesses.WindowsCommandLine(process.SafeHandle) is { } line ? Split(line) : null;
    }

    /// <summary>Whether an argument's file name is the doclens executable's or dll's; on Windows in any case.</summary>
    private static bool NamesDocLens(IReadOnlyList<string>? arguments) =>
        arguments != null && arguments.Any(argument => _doclens.Contains(
            argument[(Math.Max(argument.LastIndexOf('/'), argument.LastIndexOf('\\')) + 1)..],
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));

    /// <summary>A Windows command line's arguments: split at spaces and tabs outside double quotes, the quotes taken off.</summary>
    private static List<string> Split(string commandLine)
    {
        var arguments = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in commandLine)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c is ' ' or '\t' && !quoted)
            {
                if (current.Length > 0)
                    arguments.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0)
            arguments.Add(current.ToString());
        return arguments;
    }

    /// <summary>
    /// A Linux process's state, its parent's id and its start in clock ticks from boot, from /proc/&lt;pid&gt;/stat, or null,
    /// with <paramref name="gone"/> set when no process has the id. The command's name, field 2, is in parentheses and may
    /// hold spaces and parentheses itself, so the fields are read after the last closing one: the state is field 3, the
    /// parent field 4 and the start field 22.
    /// </summary>
    private static (char State, int Parent, long Started)? LinuxStat(int pid, out bool gone)
    {
        var text = ReadProc(pid, "stat", MaxStatBytes, out gone);
        var close = text?.LastIndexOf(')') ?? -1;
        if (text == null || close < 0)
            return null;
        var fields = text[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 19 && fields[0].Length == 1
               && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parent)
               && long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var started)
            ? (fields[0][0], parent, started)
            : null;
    }

    /// <summary>
    /// A file of /proc/&lt;pid&gt;/, up to <paramref name="most"/> bytes, or null when it cannot be read, with
    /// <paramref name="gone"/> set when that is because no process has the id.
    /// </summary>
    private static string? ReadProc(int pid, string file, int most, out bool gone)
    {
        gone = false;
        try
        {
            using var stream = new FileStream($"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/{file}", FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite);
            var bytes = new byte[most];
            var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            return Encoding.UTF8.GetString(bytes, 0, read);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            gone = true;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A failure that means the system did not say what was asked: no process of the id, one that ended, one this user may
    /// not read, or a call the system does not have.
    /// </summary>
    private static bool Unreadable(Exception ex) =>
        ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException or IOException
            or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException;
}
