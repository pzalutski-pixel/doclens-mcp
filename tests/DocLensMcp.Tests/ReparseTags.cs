using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DocLensMcp.Tests;

/// <summary>
/// A reparse point that is no link, like the one on a file a sync client keeps in the cloud: the
/// reparse-point attribute and a tag, but no link target (Windows only). The tag is the test's own,
/// outside Microsoft's range and so carrying a GUID, which NTFS lets anyone who may write the file
/// set, unlike a symbolic link's; no filter handles it, so the file's data cannot be opened while it
/// is tagged, though its attributes and entry can. Disposing removes the tag.
/// </summary>
internal sealed class ReparseTags : IDisposable
{
    /// <summary>The tag: bit 31 clear, so a tag nobody at Microsoft named, and neither a name surrogate nor a directory's.</summary>
    private const uint Tag = 0x00000D0C;

    private static readonly Guid _owner = new("5d0c1e25-0000-4000-8000-00000000d0c1");

    private readonly string _file;

    private ReparseTags(string file)
    {
        _file = file;
    }

    /// <summary>Tags an existing file, or returns what the platform said instead.</summary>
    public static (ReparseTags? Tagged, string? Problem) TryTag(string file)
    {
        var problem = Control(file, SetReparsePoint, Buffer(data: new byte[] { 1, 2, 3, 4 }));
        return problem == null ? (new ReparseTags(file), null) : (null, problem);
    }

    public void Dispose() => Control(_file, DeleteReparsePoint, Buffer(data: Array.Empty<byte>()));

    /// <summary>A REPARSE_GUID_DATA_BUFFER: the tag, the data's length, a reserved word, the GUID, the data.</summary>
    private static byte[] Buffer(byte[] data)
    {
        var buffer = new byte[24 + data.Length];
        BitConverter.GetBytes(Tag).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)data.Length).CopyTo(buffer, 4);
        _owner.ToByteArray().CopyTo(buffer, 8);
        data.CopyTo(buffer, 24);
        return buffer;
    }

    /// <summary>One file-system control on the file's own entry, never on what a tag would lead to; null when it succeeded.</summary>
    private static string? Control(string file, uint code, byte[] input)
    {
        using var handle = CreateFileW(file, GenericRead | GenericWrite, 7, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
            return $"the file could not be opened: error {Marshal.GetLastWin32Error()}";
        return DeviceIoControl(handle, code, input, input.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)
            ? null
            : $"the file system refused the reparse point: error {Marshal.GetLastWin32Error()}";
    }

    private const uint SetReparsePoint = 0x000900A4;
    private const uint DeleteReparsePoint = 0x000900AC;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize,
        out int returned, IntPtr overlapped);
}
