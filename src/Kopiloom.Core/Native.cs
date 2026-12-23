using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kopiloom.Core;

static partial class Native
{
    const uint MOVEFILE_REPLACE_EXISTING = 0x1;
    const uint MOVEFILE_WRITE_THROUGH = 0x8;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string target, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(SafeFileHandle handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumePathName(string path, char* volumePath, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(string directory, out ulong freeForUser, out ulong total, out ulong totalFree);

    /// <summary>Renames a file, replacing the target if asked, and returns only once the rename is on disk.</summary>
    public static void Rename(string existing, string target, bool replace)
    {
        uint flags = MOVEFILE_WRITE_THROUGH | (replace ? MOVEFILE_REPLACE_EXISTING : 0);
        if (!MoveFileEx(LongPath(existing), LongPath(target), flags))
            throw Win32IO(Marshal.GetLastPInvokeError(), target);
    }

    public static void Flush(SafeFileHandle handle)
    {
        if (!FlushFileBuffers(handle))
            throw Win32IO(Marshal.GetLastPInvokeError(), null);
    }

    public static unsafe string? VolumeOf(string path)
    {
        char* buffer = stackalloc char[1024];
        return GetVolumePathName(LongPath(path), buffer, 1024) ? new string(buffer) : null;
    }

    public static long? FreeBytes(string directory) =>
        GetDiskFreeSpaceEx(directory, out ulong free, out _, out _) ? (long)free : null;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize,
        void* output, uint outputSize, out uint returned, nint overlapped);

    [StructLayout(LayoutKind.Sequential)]
    struct StorageDeviceNumber
    {
        public uint DeviceType, DeviceNumber, PartitionNumber;
    }

    /// <summary>Names the physical disk or server a path is on, so jobs that share one can be queued.</summary>
    /// <returns><c>\\server</c> for a network path, <c>disk:N</c> for a local disk, or <c>volume:X</c>
    /// when the disk cannot be read.</returns>
    public static unsafe string DiskKey(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\" + path[2..].Split('\\')[0].ToLowerInvariant();

        string volume = VolumeOf(path) ?? Path.GetPathRoot(path) ?? path;
        const uint FILE_SHARE_READ_WRITE = 3, OPEN_EXISTING = 3, IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D1080;
        // Opening a volume with no access rights needs no admin, and is enough for this query.
        using var device = CreateFile(@"\\.\" + volume.TrimEnd('\\'), 0, FILE_SHARE_READ_WRITE, 0, OPEN_EXISTING, 0, 0);
        if (!device.IsInvalid)
        {
            StorageDeviceNumber number;
            if (DeviceIoControl(device, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, &number, (uint)sizeof(StorageDeviceNumber), out _, 0))
                return "disk:" + number.DeviceNumber;
        }
        return "volume:" + volume.ToLowerInvariant();
    }

    /// <summary>Adds the <c>\\?\</c> prefix so calls made here are not limited to 260 characters.</summary>
    static string LongPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + Path.GetFullPath(path);

    static IOException Win32IO(int error, string? path) =>
        new(path is null ? new Win32Exception(error).Message : $"{new Win32Exception(error).Message} : '{path}'", unchecked((int)0x80070000) | error);
}

/// <summary>Sorts Windows errors into the kinds the engine treats differently.</summary>
public static class Win32Errors
{
    public const int FileNotFound = 2, PathNotFound = 3, AccessDenied = 5, NotReady = 21, HandleDiskFull = 39,
        BadNetPath = 53, NetworkBusy = 54, DevNotExist = 55, UnexpNetErr = 59, NetNameDeleted = 64, BadNetName = 67,
        DiskFull = 112, SemTimeout = 121, NoNetwork = 1222, ConnectionInvalid = 1229, NetworkUnreachable = 1231,
        HostUnreachable = 1232, ConnectionAborted = 1236;

    /// <summary>A symbolic link that Windows is set not to follow.</summary>
    /// <remarks>Decided by this PC's <c>fsutil behavior SymlinkEvaluation</c> setting, which by default refuses links
    /// stored on another PC; the same file fails every time.</remarks>
    public const int SymlinkClassDisabled = 1463;

    public static int CodeOf(Exception e) => e switch
    {
        UnauthorizedAccessException => AccessDenied,
        _ when (e.HResult & 0xFFFF0000) == 0x80070000 => e.HResult & 0xFFFF,
        FileNotFoundException => FileNotFound,
        DirectoryNotFoundException => PathNotFound,
        _ => 0,
    };

    /// <summary>The source or destination is out of reach, not a problem with one file.</summary>
    public static bool IsNetwork(int code) => code is NotReady or BadNetPath or NetworkBusy or DevNotExist or UnexpNetErr
        or NetNameDeleted or BadNetName or SemTimeout or NetworkUnreachable or HostUnreachable or ConnectionAborted
        or NoNetwork or ConnectionInvalid;

    public static bool IsNotFound(int code) => code is FileNotFound or PathNotFound;

    public static bool IsDiskFull(int code) => code is DiskFull or HandleDiskFull;
}

public static class Disks
{
    /// <inheritdoc cref="Native.DiskKey"/>
    public static string KeyOf(string path) => Native.DiskKey(path);
}
